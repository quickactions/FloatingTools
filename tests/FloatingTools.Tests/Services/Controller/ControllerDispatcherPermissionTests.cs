using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The owner's permission policies, instruction binding (only the AI Menu process
/// serving the owner's own instruction can run item or content operations), approvals answered
/// only through the Controller tool, the self-description reads, and the tool workflows against a
/// fake workspace. Synthetic data only.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private static readonly ControllerPeer AiMenu = new(4242, @"C:\Apps\AiMenu\AiMenu.exe");
    private static readonly ControllerPeer Stranger = new(5151, @"C:\Users\x\AppData\Local\Temp\AiMenu.exe");

    private static World WorkspaceWorld(FakeWorkspace? workspace = null, bool contentDisclosure = false) =>
        new() { Workspace = workspace ?? new FakeWorkspace(), ContentDisclosureAvailable = contentDisclosure };

    /// <summary>The owner's instruction in progress, answered by <see cref="AiMenu"/>.</summary>
    private static IDisposable OwnerInstruction(World world)
    {
        var scope = world.Instruction.Begin();
        world.Instruction.IdentifyServer(AiMenu.ProcessId, AiMenu.ImagePath);
        return scope;
    }

    /// <summary>Answers every approval as the owner would in the Controller tool, and records what was asked.</summary>
    private static List<ControllerApprovalRequest> AnswerApprovals(World world, ControllerApprovalAnswer answer)
    {
        var asked = new List<ControllerApprovalRequest>();
        world.Approvals.Requested += request =>
        {
            asked.Add(request);
            request.TryAnswer(answer);
        };
        return asked;
    }

    // ------------------------------------------------------------------ self-description

    [Fact]
    public async Task Capabilities_ListEveryOperationWithItsCategoryAndPolicy_AndNeverOffersDestructive()
    {
        var world = WorkspaceWorld();

        var response = await world.Run(ControllerOperations.CapabilitiesRead, new EmptyArguments());

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        var data = response.Data!.Value.Deserialize<ControllerCapabilitiesData>(ControllerProtocol.Json)!;
        Assert.Equal(ControllerPermissions.Categories.Count, data.Categories.Count);
        Assert.Equal(ControllerPermissionPolicy.Unavailable, data.Categories.Single(c => c.Category == ControllerPermissionCategory.Destructive).Policy);
        Assert.Equal(ControllerPermissionPolicy.Unavailable, data.Categories.Single(c => c.Category == ControllerPermissionCategory.ContentDisclosure).Policy);
        Assert.Equal(ControllerPermissionPolicy.Ask, data.Categories.Single(c => c.Category == ControllerPermissionCategory.ExternalSend).Policy);
        Assert.Equal(ControllerOperations.All.Where(o => o != ControllerOperations.BatchRun), data.Operations.Select(o => o.Operation));
        Assert.Equal(ControllerPermissionCategory.ItemCreate, data.Operations.Single(o => o.Operation == ControllerOperations.NotesAppend).Category);
        Assert.False(response.Changed);
    }

    [Fact]
    public async Task Capabilities_WithoutTheWorkspace_ListOnlyWhatCanRun()
    {
        var world = new World();

        var response = await world.Run(ControllerOperations.CapabilitiesRead, new EmptyArguments());

        var data = response.Data!.Value.Deserialize<ControllerCapabilitiesData>(ControllerProtocol.Json)!;
        Assert.DoesNotContain(data.Operations, o => o.Operation == ControllerOperations.NotesOpen);
        Assert.Contains(data.Operations, o => o.Operation == ControllerOperations.Dock);
    }

    [Fact]
    public async Task Capabilities_FollowTheOwnersChoices()
    {
        var world = WorkspaceWorld();
        world.Permissions.Set(ControllerPermissionCategory.SettingsChange, ControllerPermissionPolicy.Deny);

        var response = await world.Run(ControllerOperations.CapabilitiesRead, new EmptyArguments());

        var data = response.Data!.Value.Deserialize<ControllerCapabilitiesData>(ControllerProtocol.Json)!;
        Assert.Equal(ControllerPermissionPolicy.Deny, data.Operations.Single(o => o.Operation == ControllerOperations.AppearanceSet).Policy);
    }

    [Fact]
    public async Task State_NamesThePageShown_AndTheConfiguredAndAppliedTheme()
    {
        var workspace = new FakeWorkspace { Page = ControllerPage.SettingsShortcuts };
        var world = WorkspaceWorld(workspace);
        await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Light));
        // The owner put it back by hand: the state says so, whatever the conversation said before.
        world.Settings.SelectedAppearance = AppAppearanceMode.Dark;

        var state = (await world.Run(ControllerOperations.StateRead, new EmptyArguments())).State!;

        Assert.Equal(ControllerPage.SettingsShortcuts, state.Page);
        Assert.Equal(ControllerAppearance.Dark, state.Appearance);
        Assert.Equal(ControllerTheme.Dark, state.AppliedTheme);
    }

    [Theory]
    [InlineData(ControllerSettingsTopic.Languages)]
    [InlineData(ControllerSettingsTopic.Shortcuts)]
    [InlineData(ControllerSettingsTopic.AiModels)]
    public async Task SettingsRead_GivesTheTopic_WithoutAnInstruction(ControllerSettingsTopic topic)
    {
        var world = WorkspaceWorld();

        var response = await world.Run(ControllerOperations.SettingsRead, new SettingsReadArguments(topic));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.NotNull(response.Data);
        Assert.False(response.Changed);
    }

    /// <summary>
    /// The whole shortcut catalog, every shortcut with long keys, fits what AI Menu passes to its
    /// model (12 KB, with room to spare): found by the two-process run, where the Hebrew names (each
    /// character escaped as six bytes) made the real answer 13.5 KB and the read failed.
    /// </summary>
    [Fact]
    public void SettingsRead_Shortcuts_ForTheWholeCatalog_FitsAiMenusLimit()
    {
        var data = FloatingTools.App.Services.Shortcuts.ShortcutCatalog.All.Select(definition => new ControllerShortcutData(
            definition.Id, definition.Group.ToString().ToLowerInvariant(), definition.Scope.ToString().ToLowerInvariant(), definition.NameEn,
            "Ctrl+Shift+Alt+PageDown", true, false, definition.IsCustomizable)).ToArray();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, ControllerProtocol.Json).Length;
        Assert.True(bytes <= 10 * 1024, $"settings.read shortcuts is {bytes} bytes; AI Menu passes at most 12 KB.");
        Assert.DoesNotContain(@"\u05", JsonSerializer.Serialize(data, ControllerProtocol.Json), StringComparison.Ordinal); // no escaped Hebrew
    }

    [Fact]
    public async Task SettingsRead_AiModels_NeverCarriesAKey()
    {
        var world = WorkspaceWorld();

        var response = await world.Run(ControllerOperations.SettingsRead, new SettingsReadArguments(ControllerSettingsTopic.AiModels));

        var json = response.Data!.Value.GetRawText();
        Assert.DoesNotContain(FakeWorkspace.SecretKey, json, StringComparison.Ordinal);
        Assert.Contains("\"has_key\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsRead_DeniedByTheOwner_IsRefused()
    {
        var world = WorkspaceWorld();
        world.Permissions.Set(ControllerPermissionCategory.SettingsRead, ControllerPermissionPolicy.Deny);

        var response = await world.Run(ControllerOperations.SettingsRead, new SettingsReadArguments(ControllerSettingsTopic.Shortcuts));

        Assert.Equal(ControllerStatus.Denied, response.Status);
        Assert.Equal("permission_denied", response.Code);
        Assert.Null(response.Data);
    }

    // ------------------------------------------------------------------ policies and binding

    [Fact]
    public async Task ItemCreate_FromAnyoneOutsideTheOwnersInstruction_IsRefused_BeforeAnythingRuns()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        var unknown = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("x"));
        var stranger = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("x"), Stranger);
        using (OwnerInstruction(world))
        {
            // Even during an instruction, only the AI Menu process carrying it out is covered.
            var other = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("x"), Stranger);
            Assert.Equal("instruction_required", other.Code);
        }

        Assert.Equal("instruction_required", unknown.Code);
        Assert.Equal(ControllerStatus.Denied, stranger.Status);
        Assert.Equal("instruction_required", stranger.Code);
        Assert.Empty(asked);
        Assert.Equal(0, workspace.Created);
    }

    [Fact]
    public async Task ItemCreate_AsksTheOwner_AndRunsOnlyAfterAllowOnce()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world)) response = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("Ideas"), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal(ControllerPersistence.Saved, response.Persistence);
        Assert.Null(response.Inverse); // the owner undoes it in the tool (Ctrl+Z)
        Assert.Equal(1, workspace.Created);
        var item = Assert.Single(Assert.Single(asked).Items);
        Assert.Equal("Ideas", item.Detail);
        Assert.True(asked[0].CanAlwaysAllow);
        // Allow once leaves the policy as it was.
        Assert.Equal(ControllerPermissionPolicy.Ask, world.Permissions.PolicyFor(ControllerPermissionCategory.ItemCreate));
        Assert.Equal(0, world.PermissionSaves);
    }

    [Fact]
    public async Task Declined_Timeout_AndNoListener_RunNothing()
    {
        var workspace = new FakeWorkspace();
        var declined = WorkspaceWorld(workspace);
        AnswerApprovals(declined, ControllerApprovalAnswer.Deny);
        var silent = new World { Workspace = workspace, Approvals = new ControllerApprovals { Timeout = TimeSpan.FromMilliseconds(50) } };
        silent.Approvals.Requested += _ => { };
        var nobody = WorkspaceWorld(workspace);

        ControllerResponse no, late, none;
        using (OwnerInstruction(declined)) no = await declined.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-07", "Dentist"), AiMenu);
        using (OwnerInstruction(silent)) late = await silent.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-07", "Dentist"), AiMenu);
        using (OwnerInstruction(nobody)) none = await nobody.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-07", "Dentist"), AiMenu);

        Assert.Equal(("approval_declined", ControllerStatus.Denied), (no.Code, no.Status));
        Assert.Equal(("approval_timeout", ControllerStatus.Denied), (late.Code, late.Status));
        Assert.Equal(("approval_unavailable", ControllerStatus.Unavailable), (none.Code, none.Status));
        Assert.Empty(workspace.Events);
        Assert.False(no.Changed || late.Changed || none.Changed);
    }

    [Fact]
    public async Task AlwaysAllow_IsSavedForTheCategory_AndBoundToThatAiMenuProgram()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AlwaysAllow);

        using (OwnerInstruction(world)) await world.Run(ControllerOperations.QuickChatDraft, new TextArguments("hi"), AiMenu);
        Assert.Single(asked);
        Assert.Equal(ControllerPermissionPolicy.Allow, world.Permissions.PolicyFor(ControllerPermissionCategory.ItemCreate));
        Assert.Equal(AiMenu.ImagePath, world.Permissions.BoundClientPath);
        Assert.Equal(1, world.PermissionSaves);

        // Same program: no question.
        using (OwnerInstruction(world)) await world.Run(ControllerOperations.QuickChatDraft, new TextArguments("again"), AiMenu);
        Assert.Single(asked);

        // Another program at another path serving an instruction is asked again.
        using (world.Instruction.Begin())
        {
            world.Instruction.IdentifyServer(Stranger.ProcessId, Stranger.ImagePath);
            await world.Run(ControllerOperations.QuickChatDraft, new TextArguments("third"), Stranger);
        }

        Assert.Equal(2, asked.Count);
        Assert.Equal(3, workspace.Drafts.Count);
    }

    [Fact]
    public async Task ExternalSend_CanNeverBeAlwaysAllowed()
    {
        var world = new World { Workspace = new FakeWorkspace(), Approvals = new ControllerApprovals { Timeout = TimeSpan.FromMilliseconds(100) } };
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AlwaysAllow);

        Assert.False(world.Permissions.Set(ControllerPermissionCategory.ExternalSend, ControllerPermissionPolicy.Allow));
        ControllerResponse response;
        using (OwnerInstruction(world)) response = await world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Good morning"), AiMenu);

        // The approval offers no "Always allow", so that answer is not accepted; the request times out unanswered.
        Assert.False(Assert.Single(asked).CanAlwaysAllow);
        Assert.Equal(ControllerPermissionPolicy.Ask, world.Permissions.PolicyFor(ControllerPermissionCategory.ExternalSend));
        Assert.Equal("approval_timeout", response.Code);
    }

    [Fact]
    public async Task ExternalSend_ApprovalNamesTheProviderAndTheText()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        using (OwnerInstruction(world)) await world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Good morning"), AiMenu);

        var item = Assert.Single(Assert.Single(asked).Items);
        Assert.Contains("fake-provider · fake-model", item.English, StringComparison.Ordinal);
        Assert.Equal("Good morning", item.Detail);
        Assert.Equal(["Good morning"], workspace.Translated);
    }

    [Fact]
    public async Task ContentDisclosure_IsStageGated_EvenDuringAnInstruction()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse note, calendar;
        using (OwnerInstruction(world))
        {
            note = await world.Run(ControllerOperations.NotesRead, new NoteTargetArguments(ControllerNoteTarget.LastOpened), AiMenu);
            calendar = await world.Run(ControllerOperations.CalendarRead, new CalendarRangeArguments("2026-12-01", "2026-12-07"), AiMenu);
        }

        Assert.Equal("stage_gated", note.Code);
        Assert.Equal("stage_gated", calendar.Code);
        Assert.Null(note.Data);
        Assert.Empty(asked);
        Assert.Equal(0, workspace.Reads);
        Assert.False(world.Permissions.Set(ControllerPermissionCategory.ContentDisclosure, ControllerPermissionPolicy.Ask));
    }

    [Fact]
    public async Task ContentDisclosure_InTheStagedFixture_IsAskedEveryTime_AndBounded()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace, contentDisclosure: true);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world)) response = await world.Run(ControllerOperations.NotesRead, new NoteTargetArguments(ControllerNoteTarget.LastOpened), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Contains("Share the note", Assert.Single(Assert.Single(asked).Items).English, StringComparison.Ordinal);
        Assert.False(asked[0].CanAlwaysAllow);
        Assert.Equal(ControllerDispatcher.MaximumReadCharacters, workspace.LastReadLimit);
        Assert.Null(response.Before);
    }

    [Fact]
    public async Task Denied_Category_RefusesTheWholeBatch_BeforeAnyStepRuns()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Deny);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.RunBatch(Batch(null,
                (ControllerOperations.Dock, new DockArguments(ControllerDockSide.Right)),
                (ControllerOperations.NotesCreate, new NoteCreateArguments("x"))), AiMenu);

        Assert.Equal("permission_denied", response.Code);
        Assert.Empty(response.Steps!);
        Assert.Equal(DockSide.Left, world.Window.Side);
        Assert.Equal(0, workspace.Created);
    }

    [Fact]
    public async Task ADeny_DuringTheOwnersInstruction_IsCounted_ForTheControllerToolsLink()
    {
        var world = WorkspaceWorld();
        world.Permissions.Set(ControllerPermissionCategory.SettingsChange, ControllerPermissionPolicy.Deny);

        // Outside the owner's instruction: refused, and nothing is counted.
        await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Light));
        Assert.Equal(0, world.Instruction.PermissionDenials);

        using (OwnerInstruction(world))
        {
            var response = await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Light), AiMenu);
            Assert.Equal("permission_denied", response.Code);
            // Another program during the instruction is not the owner's instruction.
            await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Light), Stranger);
            Assert.Equal(1, world.Instruction.PermissionDenials);
        }

        // The count stays readable after the instruction, and the next one starts from zero.
        Assert.Equal(1, world.Instruction.PermissionDenials);
        using (world.Instruction.Begin()) Assert.Equal(0, world.Instruction.PermissionDenials);
        Assert.Equal(ControllerPermissionPolicy.Deny, world.Permissions.PolicyFor(ControllerPermissionCategory.SettingsChange));
    }

    [Fact]
    public async Task SettingsChange_DeniedByTheOwner_StopsAppearanceChanges()
    {
        var world = WorkspaceWorld();
        world.Permissions.Set(ControllerPermissionCategory.SettingsChange, ControllerPermissionPolicy.Deny);

        var response = await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Light));

        Assert.Equal("permission_denied", response.Code);
        Assert.Equal(AppAppearanceMode.System, world.Settings.SelectedAppearance);
    }

    [Fact]
    public async Task AppControl_SetToAsk_AsksEvenWithoutAnInstruction()
    {
        var world = WorkspaceWorld();
        world.Permissions.Set(ControllerPermissionCategory.AppControl, ControllerPermissionPolicy.Ask);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.Deny);

        var response = await world.Run(ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes));

        Assert.Single(asked);
        Assert.Equal("approval_declined", response.Code);
        Assert.Equal(ToolId.Translation, world.Toolbar.ActiveTool);
    }

    [Fact]
    public async Task Approval_BringsTheControllerForward_AndPutsTheViewBack_BeforeAnythingRuns()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var order = new List<string>();
        world.Approvals.Reveal = () =>
        {
            order.Add("reveal");
            return Task.FromResult<Func<Task>?>(() => { order.Add("restore:" + workspace.Drafts.Count); return Task.CompletedTask; });
        };
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        using (OwnerInstruction(world)) await world.Run(ControllerOperations.QuickChatDraft, new TextArguments("hi"), AiMenu);

        Assert.Equal(["reveal", "restore:0"], order);
        Assert.Single(workspace.Drafts);
    }

    [Fact]
    public async Task ApprovalAfterTheInstructionEnded_RunsNothing()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var scope = OwnerInstruction(world);
        world.Approvals.Requested += request =>
        {
            scope.Dispose(); // the owner stopped the instruction while the question was open
            request.TryAnswer(ControllerApprovalAnswer.AllowOnce);
        };

        var response = await world.Run(ControllerOperations.NotesCreate, new NoteCreateArguments("x"), AiMenu);

        Assert.Equal("instruction_required", response.Code);
        Assert.Equal(0, workspace.Created);
    }

    [Fact]
    public void Permissions_RefuseChoicesACategoryDoesNotOffer_AndResetForgetsTheBoundProgram()
    {
        var settings = new ControllerSettings();
        var saves = 0;
        var permissions = new ControllerPermissions(settings, () => saves++);

        Assert.False(permissions.Set(ControllerPermissionCategory.Destructive, ControllerPermissionPolicy.Allow));
        Assert.False(permissions.Set(ControllerPermissionCategory.ExternalSend, ControllerPermissionPolicy.Allow));
        Assert.True(permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Allow));
        permissions.AlwaysAllow([ControllerPermissionCategory.LocalContent], AiMenu.ImagePath);
        Assert.Equal(AiMenu.ImagePath, permissions.BoundClientPath);

        permissions.ResetAll();

        Assert.Null(settings.Permissions);
        Assert.Null(permissions.BoundClientPath);
        Assert.Equal(ControllerPermissionPolicy.Ask, permissions.PolicyFor(ControllerPermissionCategory.ItemCreate));
        Assert.Equal(3, saves);
    }

    [Fact]
    public void Permissions_IgnoreATamperedSettingsFile()
    {
        var settings = new ControllerSettings
        {
            Permissions = new() { ["ExternalSend"] = "Allow", ["Destructive"] = "Allow", ["ContentDisclosure"] = "Allow", ["ItemCreate"] = "allow" },
        };
        var permissions = new ControllerPermissions(settings, () => { });

        Assert.Equal(ControllerPermissionPolicy.Ask, permissions.PolicyFor(ControllerPermissionCategory.ExternalSend));
        Assert.Equal(ControllerPermissionPolicy.Unavailable, permissions.PolicyFor(ControllerPermissionCategory.Destructive));
        Assert.Equal(ControllerPermissionPolicy.Unavailable, permissions.PolicyFor(ControllerPermissionCategory.ContentDisclosure));
        Assert.Equal(ControllerPermissionPolicy.Ask, permissions.PolicyFor(ControllerPermissionCategory.ItemCreate)); // names are exact
    }

    [Fact]
    public void InstructionScope_TrustsOnlyTheFirstServerIdentity_AndEndsWithTheInstruction()
    {
        var scope = new ControllerInstructionScope();
        scope.IdentifyServer(AiMenu.ProcessId, AiMenu.ImagePath); // no instruction: ignored
        Assert.False(scope.Covers(AiMenu));

        using (scope.Begin())
        {
            scope.IdentifyServer(AiMenu.ProcessId, AiMenu.ImagePath);
            scope.IdentifyServer(Stranger.ProcessId, Stranger.ImagePath);
            Assert.True(scope.Covers(AiMenu));
            Assert.False(scope.Covers(Stranger));
            Assert.False(scope.Covers(ControllerPeer.Unknown));
        }

        Assert.False(scope.Covers(AiMenu));
        Assert.Null(scope.ServerPath);
    }

    // ------------------------------------------------------------------ notes

    [Fact]
    public async Task NotesOpen_ByTitle_IsResolvedInFloatingTools_AndNeedsTheInstruction()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);

        var outside = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "shopping"), Stranger);
        ControllerResponse inside;
        using (OwnerInstruction(world))
            inside = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "shopping"), AiMenu);

        Assert.Equal("instruction_required", outside.Code);
        Assert.Equal(ControllerStatus.Succeeded, inside.Status);
        Assert.Equal(FakeWorkspace.Shopping, workspace.Opened);
    }

    [Theory]
    [InlineData("Weekly", "Several notes match")]
    [InlineData("Recipes", "No note is named")]
    public async Task NotesOpen_UnclearOrMissingTitle_RunsNothing_AndTellsOnlyTheOwnerWhich(string title, string ownerReason)
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var notices = new List<string>();
        world.Approvals.Noticed += (english, _) => notices.Add(english);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, title), AiMenu);

        // AI Menu gets one answer for both (whether such a note exists is not disclosed by which code);
        // the owner, in FloatingTools, is told the reason.
        Assert.Equal("note_not_resolved", response.Code);
        Assert.DoesNotContain("ambiguous", response.Message ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Null(workspace.Opened);
        var notice = Assert.Single(notices);
        Assert.Contains(ownerReason, notice, StringComparison.Ordinal);
        Assert.Contains(title, notice, StringComparison.Ordinal);
    }

    [Fact]
    public void NoteMatch_PrefersAnExactTitle_ThenOneTitleWithAllTheWords()
    {
        (Guid, string)[] notes = [(Guid.NewGuid(), "Plan"), (Guid.NewGuid(), "Plan for trip"), (Guid.NewGuid(), "רשימת קניות לשבת")];

        Assert.Equal("Plan", ControllerNoteMatch.Find(notes, " plan ").Value!.Title);
        Assert.Equal("Plan for trip", ControllerNoteMatch.Find(notes, "TRIP plan").Value!.Title);
        Assert.Equal("רשימת קניות לשבת", ControllerNoteMatch.Find(notes, "קניות").Value!.Title);
        Assert.Equal("note_not_found", ControllerNoteMatch.Find(notes, "budget").FailureCode);
        Assert.Equal("invalid_title", ControllerNoteMatch.Find(notes, "   ").FailureCode);
    }

    [Fact]
    public async Task TranslateThenAppend_HandsTheTranslationToTheNote_InsideFloatingTools()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.RunBatch(Batch(null,
                (ControllerOperations.TranslationTranslate, new TranslateArguments("Good morning")),
                (ControllerOperations.NotesAppend, new NoteAppendArguments(ControllerNoteTarget.LastOpened, null, null, 1))), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(2, response.Steps!.Count);
        // One question for the whole plan, listing both steps.
        Assert.Equal(2, Assert.Single(asked).Items.Count);
        Assert.Equal([(FakeWorkspace.LastNote, "בוקר טוב")], workspace.Appended);
        // The translated text never travels back to AI Menu in the response.
        Assert.DoesNotContain("בוקר טוב", JsonSerializer.Serialize(response, ControllerProtocol.Json), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TranslateThenAppend_WhenTheTranslationFails_StopsWithoutAppending()
    {
        var workspace = new FakeWorkspace { TranslationFails = true };
        var world = WorkspaceWorld(workspace);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.RunBatch(Batch(null,
                (ControllerOperations.TranslationTranslate, new TranslateArguments("Good morning")),
                (ControllerOperations.NotesAppend, new NoteAppendArguments(ControllerNoteTarget.LastOpened, null, null, 1))), AiMenu);

        Assert.NotEqual(ControllerStatus.Succeeded, response.Status);
        Assert.Single(response.Steps!); // the append never ran
        Assert.Empty(workspace.Appended);
    }

    [Fact]
    public async Task NotesAppend_ToAMissingLastNote_IsRefusedBeforeAsking()
    {
        var workspace = new FakeWorkspace { HasLastNote = false };
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesAppend, new NoteAppendArguments(ControllerNoteTarget.LastOpened, null, "x"), AiMenu);

        Assert.Equal("no_last_note", response.Code);
        Assert.Empty(asked);
    }

    // ------------------------------------------------------------------ pages, shortcuts, calendar

    [Fact]
    public async Task PageOpen_OfAnotherTool_PutsTheToolBack()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        await world.Run(ControllerOperations.PanelOpen, new ExpectedToolArguments());
        workspace.OnOpenPage = _ => world.Toolbar.SelectToolCommand.Execute(ToolId.Notes);

        var response = await world.Run(ControllerOperations.PageOpen, new PageArguments(ControllerPage.FormulaGuide));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal([ControllerPage.FormulaGuide], workspace.Pages);
        Assert.Equal(ControllerOperations.Activate, response.Inverse!.Operation);
    }

    [Fact]
    public async Task ShortcutSet_ChangesTheKeys_WithAGuardedPutBack()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);

        var set = await world.Run(ControllerOperations.ShortcutSet, new ShortcutArguments("tool.notes", "Ctrl+Alt+N"));

        Assert.Equal(ControllerStatus.Succeeded, set.Status);
        Assert.True(set.Changed);
        Assert.Equal("Ctrl+Alt+N", workspace.ShortcutKeys("tool.notes"));
        var back = set.Inverse!.Arguments.Deserialize<ShortcutArguments>(ControllerProtocol.Json)!;
        Assert.Null(back.Keys); // back to its default
        Assert.Equal("Ctrl+Alt+N", back.ExpectedKeys);

        // A later manual change wins: the put-back refuses.
        workspace.SetShortcut("tool.notes", "Ctrl+Shift+N");
        var stale = await world.RunInverse(set.Inverse);
        Assert.Equal("state_changed", stale.Code);
        Assert.Equal("Ctrl+Shift+N", workspace.ShortcutKeys("tool.notes"));
    }

    [Fact]
    public async Task ShortcutSet_Conflict_IsReportedAndChangesNothing()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);

        var response = await world.Run(ControllerOperations.ShortcutSet, new ShortcutArguments("tool.notes", "Ctrl+Z"));

        Assert.Equal("shortcut_conflict", response.Code);
        Assert.False(response.Changed);
        Assert.Equal("Ctrl+Alt+1", workspace.ShortcutKeys("tool.notes"));
    }

    [Fact]
    public async Task CalendarShowDate_IsAppControl_AndAddEventIsItemCreate()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);

        var show = await world.Run(ControllerOperations.CalendarShowDate, new DateArguments("2026-12-05"));
        var add = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-05", "x"));

        Assert.Equal(ControllerStatus.Succeeded, show.Status);
        Assert.Equal(new DateOnly(2026, 12, 5), workspace.Shown);
        Assert.Equal("instruction_required", add.Code);
    }

    [Fact]
    public async Task TextCapture_OnlyStarts_TheOwnerDrawsIt()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);

        var response = await world.Run(ControllerOperations.TextCaptureStart, new EmptyArguments());

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(1, workspace.Captures);
        Assert.Null(response.Inverse);
    }

    // ------------------------------------------------------------------ real-use acceptance (Dec 2026)

    [Fact]
    public async Task NotesOpen_TheLastNote_RunsWithoutAsking_WhenFindAndOpenIsAlwaysAllowed()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.Deny);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.LastOpened, null), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(FakeWorkspace.LastNote, workspace.Opened); // that note, never the Notes overview
        Assert.Empty(asked);
    }

    [Fact]
    public async Task NotesOpen_WithNoLastNote_SaysWhy_AndOpensNothing()
    {
        var workspace = new FakeWorkspace { HasLastNote = false };
        var world = WorkspaceWorld(workspace);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.LastOpened, null), AiMenu);

        Assert.Equal(("no_last_note", ControllerStatus.NothingToDo), (response.Code, response.Status));
        Assert.Null(workspace.Opened);
        Assert.False(response.Changed);
    }

    [Fact]
    public async Task Translate_IntoALanguage_AsksFirst_NamesTheLanguage_AndSendsOnce()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Beautiful", "he"), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        var item = Assert.Single(Assert.Single(asked).Items);
        Assert.Equal(ControllerPermissionCategory.ExternalSend, item.Category);
        Assert.Contains("into he", item.English, StringComparison.Ordinal);
        Assert.Equal("Beautiful", item.Detail);
        Assert.Equal(["Beautiful"], workspace.Translated);
        Assert.Equal(["he"], workspace.TranslatedInto);
    }

    [Fact]
    public async Task Translate_Declined_SendsNothing()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        AnswerApprovals(world, ControllerApprovalAnswer.Deny);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.TranslationTranslate, new TranslateArguments("Beautiful", "he"), AiMenu);

        Assert.Equal("approval_declined", response.Code);
        Assert.Empty(workspace.Translated);
    }

    [Fact]
    public async Task TranslationPrepare_FillsTheInput_WithoutSending()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.TranslationPrepare, new TextArguments("Beautiful"), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(ControllerPermissionCategory.ItemCreate, Assert.Single(Assert.Single(asked).Items).Category);
        Assert.Empty(workspace.Translated);
    }

    [Theory]
    [InlineData("2026-12-07", "רופא שיניים")]
    [InlineData("2026-12-06", "Dentist")]
    public async Task CalendarAddEvent_AsksWithTheDateAndText_ThenAddsExactlyThat(string date, string text)
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments(date, text), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(ControllerPersistence.Saved, response.Persistence);
        var item = Assert.Single(Assert.Single(asked).Items);
        Assert.Contains(date, item.English, StringComparison.Ordinal);
        Assert.Equal(text, item.Detail);
        Assert.Equal([(DateOnly.ParseExact(date, "yyyy-MM-dd"), text)], workspace.Events);
    }

    [Fact]
    public async Task ConversationCopy_IsTheShownMessages_WithoutAsking_AndNeverAProviderCall()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.Deny);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.ConversationCopy, new ConversationArguments(ControllerConversationScope.All), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(ControllerPersistence.NotApplicable, response.Persistence);
        Assert.Equal([workspace.Conversation[ControllerConversationScope.All].PlainText], workspace.Copied);
        Assert.Empty(asked); // FloatingTools' own content, read for the owner: allowed by default
        Assert.Empty(workspace.Translated);
    }

    [Fact]
    public async Task ConversationCopy_NeedsTheOwnersInstruction()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);

        var response = await world.Run(ControllerOperations.ConversationCopy, new ConversationArguments(ControllerConversationScope.All), Stranger);

        Assert.Equal("instruction_required", response.Code);
        Assert.Empty(workspace.Copied);
    }

    [Theory]
    [InlineData(ControllerConversationScope.Selected, "no_selection")]
    [InlineData(ControllerConversationScope.LastAnswer, "no_answer")]
    [InlineData(ControllerConversationScope.All, "nothing_to_copy")]
    public async Task Conversation_WithNoSuchMessages_SaysWhich_AndAsksNothing(ControllerConversationScope scope, string code)
    {
        var workspace = new FakeWorkspace();
        workspace.Conversation.Clear();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse copy, note;
        using (OwnerInstruction(world))
        {
            copy = await world.Run(ControllerOperations.ConversationCopy, new ConversationArguments(scope), AiMenu);
            note = await world.Run(ControllerOperations.ConversationToNote, new ConversationNoteArguments(scope), AiMenu);
        }

        Assert.Equal((code, ControllerStatus.NothingToDo), (copy.Code, copy.Status));
        Assert.Equal((code, ControllerStatus.NothingToDo), (note.Code, note.Status));
        Assert.Empty(asked);
        Assert.Empty(workspace.Copied);
        Assert.Empty(workspace.Transferred);
    }

    [Fact]
    public async Task ConversationToNote_AsksFirst_ShowingTheExactText_ThenAddsTheMarkdown()
    {
        var workspace = new FakeWorkspace();
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse created, appended;
        using (OwnerInstruction(world))
        {
            created = await world.Run(ControllerOperations.ConversationToNote, new ConversationNoteArguments(ControllerConversationScope.All), AiMenu);
            appended = await world.Run(ControllerOperations.ConversationToNote,
                new ConversationNoteArguments(ControllerConversationScope.LastAnswer, ControllerNoteTarget.LastOpened), AiMenu);
        }

        Assert.Equal(ControllerStatus.Succeeded, created.Status);
        Assert.Equal(ControllerPersistence.Saved, created.Persistence);
        Assert.Equal(ControllerStatus.Succeeded, appended.Status);
        var first = Assert.Single(asked[0].Items);
        Assert.Equal(ControllerPermissionCategory.ItemCreate, first.Category);
        Assert.Equal("Put 3 message(s) of this conversation in a new note (exact copy)", first.English);
        Assert.Equal(workspace.Conversation[ControllerConversationScope.All].PlainText, first.Detail);
        Assert.Equal("Add 1 message(s) of this conversation to the end of “Journal” (exact copy)", Assert.Single(asked[1].Items).English);
        Assert.Equal(
            [((Guid?)null, workspace.Conversation[ControllerConversationScope.All].Markdown), (FakeWorkspace.LastNote, "**Done**")],
            workspace.Transferred);
    }

    [Fact]
    public async Task ConversationToNote_Declined_OrTooLong_AddsNothing()
    {
        var workspace = new FakeWorkspace();
        var declined = WorkspaceWorld(workspace);
        AnswerApprovals(declined, ControllerApprovalAnswer.Deny);
        ControllerResponse no;
        using (OwnerInstruction(declined))
            no = await declined.Run(ControllerOperations.ConversationToNote, new ConversationNoteArguments(ControllerConversationScope.All), AiMenu);

        var huge = new string('a', ApplicationToolHandoff.MaximumHandoffLength + 1);
        workspace.Conversation[ControllerConversationScope.All] = new ControllerTranscript(200, huge, huge);
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);
        ControllerResponse tooLong;
        using (OwnerInstruction(world))
            tooLong = await world.Run(ControllerOperations.ConversationToNote, new ConversationNoteArguments(ControllerConversationScope.All), AiMenu);

        Assert.Equal("approval_declined", no.Code);
        Assert.Equal(("too_long", ControllerStatus.InvalidInput), (tooLong.Code, tooLong.Status));
        Assert.Empty(asked);
        Assert.Empty(workspace.Transferred);
    }

    [Fact]
    public async Task ConversationToNote_ToAMissingLastNote_IsRefusedBeforeAsking()
    {
        var workspace = new FakeWorkspace { HasLastNote = false };
        var world = WorkspaceWorld(workspace);
        var asked = AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        ControllerResponse response;
        using (OwnerInstruction(world))
            response = await world.Run(ControllerOperations.ConversationToNote,
                new ConversationNoteArguments(ControllerConversationScope.All, ControllerNoteTarget.LastOpened), AiMenu);

        Assert.Equal("no_last_note", response.Code);
        Assert.Empty(asked);
        Assert.Empty(workspace.Transferred);
    }

    [Fact]
    public async Task Refusals_AreReportedToTheSettingsPage_WithTheirCode()
    {
        var workspace = new FakeWorkspace { HasLastNote = false };
        var world = WorkspaceWorld(workspace);

        using (OwnerInstruction(world))
            await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.LastOpened, null), AiMenu);

        var activity = Assert.Single(world.Activity);
        Assert.Equal(ControllerOperations.NotesOpen, activity.Operation);
        Assert.Equal("no_last_note", activity.Code);
    }

    // ------------------------------------------------------------------ fakes

    private sealed class FakeWorkspace : IControllerWorkspace
    {
        public const string SecretKey = "sk-synthetic-should-never-appear";
        public static readonly Guid LastNote = Guid.Parse("00000000-0000-0000-0000-000000000001");
        public static readonly Guid Shopping = Guid.Parse("00000000-0000-0000-0000-000000000002");

        private readonly Dictionary<string, string?> _custom = new(StringComparer.Ordinal);

        private readonly (Guid Id, string Title)[] _notes =
        [
            (LastNote, "Journal"), (Shopping, "Shopping list"),
            (Guid.NewGuid(), "Weekly plan A"), (Guid.NewGuid(), "Weekly plan B"),
        ];

        public ControllerPage? Page { get; set; }
        public bool HasLastNote { get; init; } = true;
        public bool TranslationFails { get; init; }
        public Action<ControllerPage>? OnOpenPage { get; set; }
        public List<ControllerPage> Pages { get; } = [];
        public Guid? Opened { get; private set; }
        public int Created { get; private set; }
        public List<(Guid, string)> Appended { get; } = [];
        public List<string> Drafts { get; } = [];
        public List<string> Translated { get; } = [];
        public List<(DateOnly, string)> Events { get; } = [];
        public DateOnly? Shown { get; private set; }
        public int Reads { get; private set; }
        public int LastReadLimit { get; private set; }
        public int Captures { get; private set; }

        public Task<OperationResult<bool>> OpenPageAsync(ControllerPage page, ControllerStepAuthority authority)
        {
            Pages.Add(page);
            Page = page;
            OnOpenPage?.Invoke(page);
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public ControllerLanguagesData Languages() => new(ControllerLanguage.English, "he", "en", "he", false, true);

        public IReadOnlyList<ControllerShortcutData> Shortcuts() =>
        [
            new("tool.notes", "tools", "global", "Open Notes", ShortcutKeys("tool.notes")!, _custom.ContainsKey("tool.notes"), false, true),
            new("edit.undo", "editing", "tool", "Undo", "Ctrl+Z", false, false, false),
        ];

        /// <summary>The Translation route now (a test changes it to simulate the owner changing provider or model).</summary>
        public ControllerRouteBinding TranslationRoute { get; set; } = new("fake-provider", "fake-model");

        public ControllerAiData AiModels() => new(
            [new ControllerAiRouteData("translation", TranslationRoute.Provider, TranslationRoute.Model, true)],
            [new ControllerAiProviderData("fake-provider", "Fake", HasKey: SecretKey.Length > 0)]);

        public string? ShortcutKeys(string id) => id switch
        {
            "tool.notes" => _custom.TryGetValue(id, out var keys) ? keys ?? string.Empty : "Ctrl+Alt+1",
            "edit.undo" => "Ctrl+Z",
            _ => null,
        };

        public OperationResult<bool> SetShortcut(string id, string? keys)
        {
            if (id != "tool.notes") return OperationResult<bool>.Failure(OperationStatus.NothingFound, "No such shortcut.", "shortcut_not_found");
            if (keys == "Ctrl+Z") return OperationResult<bool>.Failure(OperationStatus.InvalidInput, "Ctrl+Z is taken.", "shortcut_conflict");
            if (keys is null) _custom.Remove(id);
            else _custom[id] = keys;
            return OperationResult<bool>.Success(true);
        }

        public OperationResult<NoteHandoffTarget> FindNote(ControllerNoteTarget target, string? title) => target == ControllerNoteTarget.LastOpened
            ? HasLastNote
                ? OperationResult<NoteHandoffTarget>.Success(new NoteHandoffTarget(LastNote, "Journal"))
                : OperationResult<NoteHandoffTarget>.Failure(OperationStatus.NothingFound, "No note was opened yet.", "no_last_note")
            : ControllerNoteMatch.Find(_notes, title ?? string.Empty);

        public Task<OperationResult<bool>> OpenNoteAsync(Guid id, ControllerStepAuthority authority)
        {
            Opened = id;
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        /// <summary>Runs after a note is created (a test changes things mid-batch here).</summary>
        public Action? AfterCreate { get; set; }

        /// <summary>When set, an event added here is recorded in this history, as the real Calendar does ("Event added").</summary>
        public ApplicationHistory? History { get; set; }

        public Task<OperationResult<Guid>> CreateNoteAsync(string? text, ControllerStepAuthority authority)
        {
            Created++;
            AfterCreate?.Invoke();
            return Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid()));
        }

        public Task<OperationResult<Guid>> AppendToNoteAsync(Guid id, string text, ControllerStepAuthority authority)
        {
            Appended.Add((id, text));
            return Task.FromResult(OperationResult<Guid>.Success(id));
        }

        public ControllerNoteData ReadNote(Guid id, int maximumCharacters)
        {
            Reads++;
            LastReadLimit = maximumCharacters;
            return new ControllerNoteData("Journal", "Synthetic text", false);
        }

        public Task<OperationResult<bool>> ShowCalendarDateAsync(DateOnly date, ControllerStepAuthority authority)
        {
            Shown = date;
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public ControllerPage? CurrentPage() => Page;

        /// <summary>
        /// Runs after the event is added and recorded, while the real workspace would still be
        /// showing Calendar (a test records the owner's own change here, or revokes authorization).
        /// </summary>
        public Func<Task>? AfterAddEvent { get; set; }

        /// <summary>The step each added event recorded, as the Calendar's command returns it.</summary>
        public List<IReversibleAction> RecordedEvents { get; } = [];

        public async Task<OperationResult<ControllerAddedItem>> AddCalendarEventAsync(DateOnly date, string text, ControllerStepAuthority authority)
        {
            authority.ThrowIfRevoked();
            var added = (date, text);
            Events.Add(added);
            IReversibleAction? recorded = null;
            if (History is { } history)
            {
                recorded = new TestAction(HistoryContext.Calendar, () => Events.Remove(added));
                history.Record(recorded);
                RecordedEvents.Add(recorded);
            }

            if (AfterAddEvent is { } after) await after();
            return OperationResult<ControllerAddedItem>.Success(new ControllerAddedItem(Guid.NewGuid(), recorded));
        }

        public ControllerCalendarData ReadCalendar(DateOnly from, DateOnly to, int maximumEvents)
        {
            Reads++;
            return new ControllerCalendarData([], false);
        }

        public Task<OperationResult<Guid>> NewChatAsync(ControllerStepAuthority authority) =>
            Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid()));

        public bool ComposerFloating { get; private set; }

        public bool IsComposerFloating() => ComposerFloating;

        public Task<OperationResult<bool>> FloatComposerAsync(ControllerStepAuthority authority)
        {
            ComposerFloating = true;
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public Task<OperationResult<bool>> DraftChatAsync(string text, ControllerStepAuthority authority)
        {
            Drafts.Add(text);
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public Task<OperationResult<bool>> PrepareTranslationAsync(string text, ControllerStepAuthority authority) =>
            Task.FromResult(OperationResult<bool>.Success(true));

        public List<string?> TranslatedInto { get; } = [];

        /// <summary>The route each translation was bound to by its approval.</summary>
        public List<ControllerRouteBinding?> ApprovedRoutes { get; } = [];

        /// <summary>Runs before a translation is "sent" (a test can block it, or change things meanwhile).</summary>
        public Func<CancellationToken, Task>? BeforeTranslate { get; set; }

        public async Task<OperationResult<ControllerTranslation>> TranslateAsync(string text, string? language, ControllerRouteBinding? approvedRoute, ControllerStepAuthority authority)
        {
            var cancellationToken = authority.Token;

            ApprovedRoutes.Add(approvedRoute);
            if (BeforeTranslate is { } before) await before(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // As the real workspace: nothing is sent unless the route is still the approved one.
            if (approvedRoute is not null && approvedRoute != TranslationRoute)
                return OperationResult<ControllerTranslation>.Failure(OperationStatus.InvalidInput, "The route changed.", "approval_stale");
            Translated.Add(text);
            TranslatedInto.Add(language);
            return TranslationFails
                ? OperationResult<ControllerTranslation>.Failure(OperationStatus.Unavailable, "The provider is not set up.", "provider_unavailable")
                : OperationResult<ControllerTranslation>.Success(new ControllerTranslation("בוקר טוב"));
        }

        public OperationResult<bool> StartTextCapture()
        {
            Captures++;
            return OperationResult<bool>.Success(true);
        }

        /// <summary>The conversation's messages per scope (null: none).</summary>
        public Dictionary<ControllerConversationScope, ControllerTranscript> Conversation { get; } = new()
        {
            [ControllerConversationScope.All] = new(3, "Me: open my last note" + "\n\n" + "AI Menu: Done",
                "# Controller conversation" + "\n\n" + "**Me:** open my last note" + "\n\n" + "**AI Menu:** **Done**"),
            [ControllerConversationScope.LastAnswer] = new(1, "Done", "**Done**"),
        };

        public List<string> Copied { get; } = [];
        public List<(Guid? Note, string Markdown)> Transferred { get; } = [];

        public ControllerTranscript? Transcript(ControllerConversationScope scope) => Conversation.GetValueOrDefault(scope);

        public OperationResult<bool> CopyTranscript(ControllerTranscript transcript)
        {
            Copied.Add(transcript.PlainText);
            return OperationResult<bool>.Success(true);
        }

        public Task<OperationResult<Guid>> TranscriptToNoteAsync(ControllerTranscript transcript, Guid? noteId, ControllerStepAuthority authority)
        {
            Transferred.Add((noteId, transcript.Markdown));
            return Task.FromResult(OperationResult<Guid>.Success(noteId ?? Guid.NewGuid()));
        }
    }
}
