using System.Text.Json;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.History;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// Codex review H2 and H3: authorization holds at every side effect, not only at the start; an
/// approval counts only for what it was asked for; and a Controller Undo in a content history takes
/// back exactly one change the Controller made, by its receipt, never the owner's own changes.
/// Synthetic data and fake workspaces only.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private static readonly ControllerPeer OtherAiMenu = new(4343, @"C:\Apps\Other\AiMenu.exe");

    private static ParsedControllerRequest FromInverse(ControllerInverse inverse) =>
        new("undo-1", inverse.Operation, inverse.Arguments.Deserialize(ControllerOperations.Arguments[inverse.Operation], ControllerProtocol.Json)!);

    private static Task<ControllerResponse> RunInverse(World world, ControllerInverse inverse, ControllerPeer peer)
    {
        var request = FromInverse(inverse);
        return world.Run(request.Operation, request.Arguments!, peer);
    }

    private static (World World, FakeWorkspace Workspace) CalendarWorld()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        workspace.History = world.History;
        return (world, workspace);
    }

    // ------------------------------------------------------------------ H3 receipts

    [Fact]
    public async Task AControllerChange_ReturnsAReceipt_AndOnlyThatChangeIsUndoneWithIt_Once()
    {
        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var date = new DateOnly(2026, 12, 20);

        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments(date.ToString("yyyy-MM-dd"), "Synthetic dentist"), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, added.Status);
        var inverse = Assert.IsType<ControllerInverse>(added.Inverse);
        Assert.Equal(ControllerOperations.HistoryUndo, inverse.Operation);
        var receipt = Assert.IsType<HistoryArguments>(FromInverse(inverse).Arguments).Receipt;
        Assert.Matches("^[0-9a-f]{32}$", receipt);
        Assert.Single(workspace.Events);

        ControllerResponse undone, again;
        using (OwnerInstruction(world))
        {
            undone = await RunInverse(world, inverse, AiMenu);
            again = await RunInverse(world, inverse, AiMenu);
        }

        Assert.Equal(ControllerStatus.Succeeded, undone.Status);
        Assert.Empty(workspace.Events);
        // Single use: the same receipt does nothing a second time.
        Assert.Equal("receipt_stale", again.Code);
        Assert.False(again.Changed);
    }

    [Fact]
    public async Task AReceipt_IsStale_OnceTheOwnerChangedTheSameHistory_AndTheOwnersChangeStays()
    {
        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic"), AiMenu);
        var ownersUndone = false;
        world.History.Record(new TestAction(HistoryContext.Calendar, () => ownersUndone = true));

        ControllerResponse undo;
        using (OwnerInstruction(world))
            undo = await RunInverse(world, added.Inverse!, AiMenu);

        Assert.Equal(ControllerStatus.Conflict, undo.Status);
        Assert.Equal("receipt_stale", undo.Code);
        Assert.False(ownersUndone);
        Assert.Single(workspace.Events);
        Assert.True(world.History.CanUndo(HistoryContext.Calendar));
    }

    [Fact]
    public async Task AReceipt_TouchesOnlyItsOwnHistory_InAMixedHistory()
    {
        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var notesUndone = false;
        world.History.Record(new TestAction(HistoryContext.Notes, () => notesUndone = true));

        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic"), AiMenu);
        ControllerResponse undo;
        using (OwnerInstruction(world))
            undo = await RunInverse(world, added.Inverse!, AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, undo.Status);
        Assert.Empty(workspace.Events);
        Assert.False(notesUndone);
        Assert.True(world.History.CanUndo(HistoryContext.Notes));
    }

    [Fact]
    public async Task AReceipt_IsRefused_ForgedForAnotherHistoryOrProgram_OrWithoutTheOwnersInstruction()
    {
        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic"), AiMenu);
        var receipt = ((HistoryArguments)FromInverse(added.Inverse!).Arguments!).Receipt!;

        // Without an instruction: not even looked at.
        var noInstruction = await RunInverse(world, added.Inverse!, AiMenu);
        Assert.Equal("instruction_required", noInstruction.Code);

        ControllerResponse forged, otherContext, otherProgram;
        using (OwnerInstruction(world))
        {
            forged = await world.Run(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.Calendar, Receipt: new string('a', 32)), AiMenu);
            otherContext = await world.Run(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.Notes, Receipt: receipt), AiMenu);
        }

        // Another AI Menu program serving an instruction of its own cannot use this program's receipt.
        var other = world.Instruction.Begin();
        world.Instruction.IdentifyServer(OtherAiMenu.ProcessId, OtherAiMenu.ImagePath);
        using (other)
            otherProgram = await RunInverse(world, added.Inverse!, OtherAiMenu);

        Assert.Equal("receipt_stale", forged.Code);
        Assert.Equal("receipt_stale", otherContext.Code);
        Assert.Equal("receipt_stale", otherProgram.Code);
        Assert.Single(workspace.Events);
    }

    [Fact]
    public async Task ContentUndo_IsItemCreate_NotAppControl_SoDenyingItemsStopsIt()
    {
        Assert.Equal(ControllerPermissionCategory.ItemCreate,
            ControllerOperations.Category(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.Calendar, Receipt: new string('a', 32))));
        Assert.Equal(ControllerPermissionCategory.AppControl,
            ControllerOperations.Category(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.ToolOrder)));

        var (world, workspace) = CalendarWorld();
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        ControllerResponse added;
        using (OwnerInstruction(world))
            added = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", "Synthetic"), AiMenu);
        world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Deny);

        ControllerResponse undo;
        using (OwnerInstruction(world))
            undo = await RunInverse(world, added.Inverse!, AiMenu);

        Assert.Equal("permission_denied", undo.Code);
        Assert.Single(workspace.Events);
    }

    [Theory]
    [InlineData("calendar", "ABC", false)]
    [InlineData("calendar", "0123456789ABCDEF0123456789ABCDEF", false)]
    [InlineData("tool_order", "0123456789abcdef0123456789abcdef", false)]
    [InlineData("calendar", "0123456789abcdef0123456789abcdef", true)]
    public void TheParser_AcceptsOnlyAWellFormedReceipt_InAContentHistory(string context, string receipt, bool valid)
    {
        var json = $"{{\"protocol\":\"{ControllerProtocol.Name}\",\"version\":{ControllerProtocol.Version},\"request_id\":\"r1\",\"operation\":\"history.undo\",\"arguments\":{{\"context\":\"{context}\",\"receipt\":\"{receipt}\"}}}}";

        var error = ControllerRequestParser.TryParse(System.Text.Encoding.UTF8.GetBytes(json), out var parsed);

        if (valid)
        {
            Assert.Null(error);
            Assert.Equal(receipt, Assert.IsType<HistoryArguments>(parsed!.Arguments).Receipt);
        }
        else
        {
            Assert.Equal(ControllerStatus.InvalidInput, error!.Status);
        }
    }

    // ------------------------------------------------------------------ H2 approvals bound to their moment

    [Fact]
    public async Task AnAlwaysAllow_AnsweredAfterTheInstructionEnded_RunsNothing_AndSavesNothing()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        IDisposable? instruction = null;
        world.Approvals.Requested += request =>
        {
            instruction!.Dispose(); // the owner stops the instruction while the approval is open
            request.TryAnswer(ControllerApprovalAnswer.AlwaysAllow);
        };

        instruction = OwnerInstruction(world);
        var response = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("Synthetic"), AiMenu);

        Assert.Equal("instruction_required", response.Code);
        Assert.Equal(0, workspace.Created);
        Assert.False(world.Permissions.AllowsWithoutAsking(ControllerPermissionCategory.ItemCreate, AiMenu.ImagePath));
        Assert.Equal(0, world.PermissionSaves);
    }

    [Fact]
    public async Task AnApproval_AnsweredAfterAPermissionChanged_RunsNothing_AndSavesNothing()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        world.Approvals.Requested += request =>
        {
            world.Permissions.Set(ControllerPermissionCategory.SettingsChange, ControllerPermissionPolicy.Deny);
            request.TryAnswer(ControllerApprovalAnswer.AlwaysAllow);
        };
        var savesBefore = world.PermissionSaves;

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("Synthetic"), AiMenu);

        Assert.Equal("approval_stale", response.Code);
        Assert.Equal(0, workspace.Created);
        Assert.False(world.Permissions.AllowsWithoutAsking(ControllerPermissionCategory.ItemCreate, AiMenu.ImagePath));
        Assert.Equal(savesBefore + 1, world.PermissionSaves); // only the owner's own change
    }

    [Fact]
    public async Task AnApproval_IsBound_ToTheRequestProcessInstructionAndPermissions()
    {
        var world = WorkspaceWorld();
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.Deny);
        var revision = world.Permissions.Revision;

        using (OwnerInstruction(world))
            await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("Synthetic"), AiMenu);

        var binding = Assert.Single(asked).Binding!;
        Assert.Equal("test-1", binding.RequestId);
        Assert.Equal(AiMenu.ProcessId, binding.PeerProcessId);
        Assert.Equal(AiMenu.ImagePath, binding.PeerPath);
        Assert.Equal(world.Instruction.Generation, binding.InstructionGeneration);
        Assert.Equal(revision, binding.PermissionsRevision);
    }

    // ------------------------------------------------------------------ H2 revocation and cancellation while running

    [Fact]
    public async Task APermissionChange_DuringABatch_StopsTheStepsAfterIt_AndReportsTheDoneStepAsDone()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        world.Permissions.AlwaysAllow([ControllerPermissionCategory.ItemCreate], AiMenu.ImagePath);
        workspace.AfterCreate = () => world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Ask);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.RunBatch(Batch(null,
                (ControllerOperations.NotesCreate, new NoteCreateArguments("First")),
                (ControllerOperations.NotesCreate, new NoteCreateArguments("Second"))), AiMenu);

        Assert.Equal(1, workspace.Created);
        Assert.Equal(2, response.Steps!.Count);
        Assert.Equal(ControllerStatus.Succeeded, response.Steps[0].Status);
        Assert.True(response.Steps[0].Changed);
        Assert.Equal("authorization_changed", response.Steps[1].Code);
        Assert.False(response.Steps[1].Changed);
    }

    [Fact]
    public async Task TheInstructionEnding_DuringABatch_StopsTheStepsAfterIt()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        world.Permissions.AlwaysAllow([ControllerPermissionCategory.ItemCreate], AiMenu.ImagePath);
        var instruction = OwnerInstruction(world);
        workspace.AfterCreate = instruction.Dispose;

        var response = await world.RunBatch(Batch(null,
            (ControllerOperations.NotesCreate, new NoteCreateArguments("First")),
            (ControllerOperations.NotesCreate, new NoteCreateArguments("Second"))), AiMenu);

        Assert.Equal(1, workspace.Created);
        Assert.Equal("instruction_ended", response.Steps![1].Code);
    }

    [Fact]
    public async Task ARequestQueuedBehindAnother_IsRefused_WhenThePairingChangedMeanwhile()
    {
        var workspace = new FakeWorkspace();
        var trust = new SwitchableTrust();
        var world = new World { Workspace = workspace, ClientTrust = trust };
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var release = new TaskCompletionSource();
        workspace.BeforeTranslate = _ => release.Task;

        Task<ControllerResponse> first, queued;
        using (OwnerInstruction(world))
        {
            first = world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Synthetic", null), AiMenu);
            queued = world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("Synthetic"), AiMenu);
            trust.Refusal = "client_not_paired";
            release.SetResult();
            await Task.WhenAll(first, queued);
        }

        Assert.Equal("client_not_paired", (await queued).Code);
        Assert.Equal(0, workspace.Created);
    }

    [Fact]
    public async Task EndingTheInstruction_CancelsATranslationInProgress_AndSaysTheTextMayHaveBeenSent()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var started = new TaskCompletionSource();
        workspace.BeforeTranslate = async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        };

        var instruction = OwnerInstruction(world);
        var running = world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Synthetic", null), AiMenu);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        instruction.Dispose();
        var response = await running.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("cancelled", response.Code);
        Assert.Contains("may already have reached the provider", response.Message, StringComparison.Ordinal);
        Assert.Empty(workspace.Translated);
    }

    [Fact]
    public async Task CancelRunning_StopsTheRequestInProgress()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        var started = new TaskCompletionSource();
        workspace.BeforeTranslate = async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        };

        ControllerResponse response;
        using (OwnerInstruction(world))
        {
            var running = world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Synthetic", null), AiMenu);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            world.CancelRunning(); // what turning control off or forgetting the pairing does
            response = await running.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal("cancelled", response.Code);
        Assert.Empty(workspace.Translated);
    }

    // ------------------------------------------------------------------ approval payload and route binding

    [Fact]
    public async Task AnExternalSend_IsShownInFull_ALocalCopyIsAMarkedPreview()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.Deny);
        var text = string.Concat(Enumerable.Repeat("Synthetic paragraph. ", 100)); // 2,100 characters

        using (OwnerInstruction(world))
        {
            await world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments(text, null), AiMenu);
            await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments(text), AiMenu);
        }

        var send = Assert.Single(asked[0].Items);
        Assert.Equal(text, send.Detail);
        Assert.False(send.IsPreview);
        Assert.Contains("fake-provider · fake-model", send.English + send.Detail, StringComparison.Ordinal);
        var copy = Assert.Single(asked[1].Items);
        Assert.Equal(ControllerDispatcher.PreviewLength, copy.Detail!.Length);
        Assert.Equal(text.Length, copy.DetailLength);
        Assert.True(copy.IsPreview);
    }

    [Fact]
    public async Task ATranslation_GoesOnlyToTheApprovedProviderAndModel()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        world.Approvals.Requested += request =>
        {
            // The owner (or anything else) switches the Translation model while the approval is open.
            workspace.TranslationRoute = new("fake-provider", "another-model");
            request.TryAnswer(ControllerApprovalAnswer.AllowOnce);
        };

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Synthetic", null), AiMenu);

        Assert.Equal("approval_stale", response.Code);
        Assert.Empty(workspace.Translated);
        Assert.Equal(new ControllerRouteBinding("fake-provider", "fake-model"), Assert.Single(workspace.ApprovedRoutes));
    }

    // ------------------------------------------------------------------ note lookups

    [Fact]
    public async Task NoteLookupsByName_AreLimitedPerInstruction()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var codes = new List<string?>();

        using (OwnerInstruction(world))
            for (var attempt = 0; attempt < ControllerInstructionScope.MaximumNoteLookups + 1; attempt++)
                codes.Add((await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "Recipes " + attempt), AiMenu)).Code);
        string? nextInstruction;
        using (OwnerInstruction(world))
            nextInstruction = (await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "Recipes"), AiMenu)).Code;

        Assert.All(codes.Take(ControllerInstructionScope.MaximumNoteLookups), code => Assert.Equal("note_not_resolved", code));
        Assert.Equal("lookup_limit", codes[^1]);
        Assert.Equal("note_not_resolved", nextInstruction);
    }

    private sealed class SwitchableTrust : IAiMenuClientTrust
    {
        public string? Refusal { get; set; }

        public string? CheckClient(ControllerPeer client) => Refusal;
    }
}
