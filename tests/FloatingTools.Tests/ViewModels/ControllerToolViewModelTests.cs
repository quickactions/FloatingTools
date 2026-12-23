using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// The Controller tool's behaviour against a scripted AI Menu assistant: one instruction at a time,
/// truthful states for "not sent" and "unknown outcome", receipts with Undo, clarifications whose
/// choices become the owner's next instruction, and the recovery path. No pipe, no model.
/// </summary>
public sealed partial class ControllerToolViewModelTests
{
    private const string UndoHandle = "0123456789abcdef0123456789abcdef";

    private sealed class ScriptedAssistant : IAiMenuAssistant
    {
        private readonly Queue<Func<Task<AssistantCallResult>>> _script = new();
        public List<(string RequestId, string Operation, object Arguments)> Sent { get; } = [];

        public void Then(AssistantCallResult result) => _script.Enqueue(() => Task.FromResult(result));
        public void Then(Task<AssistantCallResult> pending) => _script.Enqueue(() => pending);

        public Task<AssistantCallResult> SendAsync(string requestId, string operation, object arguments, CancellationToken cancellationToken)
        {
            Sent.Add((requestId, operation, arguments));
            return _script.Count > 0 ? _script.Dequeue()() : Task.FromResult(Answered(AssistantStatus.Completed));
        }
    }

    private static AssistantCallResult Answered(AssistantStatus status, string? code = null, string? answer = null,
        AssistantReceipt? receipt = null, AssistantClarification? clarification = null, AssistantHello? hello = null) =>
        new(AssistantCallKind.Answered, new AssistantResponse(AssistantProtocol.Name, AssistantProtocol.Version, "x", status, code, answer,
            clarification, receipt, hello), code ?? "");

    private static AssistantCallResult Hello(params int[] versions) =>
        Answered(AssistantStatus.Completed, hello: new AssistantHello("AI Menu", "1.0", versions.Length == 0 ? [1] : versions, AssistantOperations.All, true));

    private static AssistantReceipt Receipt(AssistantOutcome outcome, string? undoId = UndoHandle, string text = "Docked left.") =>
        new(text, outcome, undoId, [new AssistantReceiptStep("dock", "saved")]);

    private static (ControllerToolViewModel Model, ScriptedAssistant Assistant, Func<int> TurnedOn) Create(bool enabled = true)
    {
        var assistant = new ScriptedAssistant();
        var on = enabled;
        var turnedOn = 0;
        var model = new ControllerToolViewModel(assistant, () => on, () => { on = true; turnedOn++; });
        return (model, assistant, () => turnedOn);
    }

    [Fact]
    public async Task Showing_TheTool_AsksAiMenuOnce_AndNeverStartsAnything()
    {
        var (model, assistant, _) = Create();
        assistant.Then(Hello());

        await model.ActivateAsync();
        await model.ActivateAsync();

        Assert.Equal(ControllerAvailability.Ready, model.Availability);
        Assert.Equal([AssistantOperations.Hello], assistant.Sent.Select(sent => sent.Operation));
        Assert.False(model.HasRecovery);
    }

    [Fact]
    public async Task AiMenuNotRunning_ShowsTheRecoveryPath_AndRetryAsksAgain()
    {
        var (model, assistant, _) = Create();
        assistant.Then(new AssistantCallResult(AssistantCallKind.Unavailable, null, "not_running"));

        await model.ActivateAsync();

        Assert.Equal(ControllerAvailability.AiMenuNotRunning, model.Availability);
        Assert.Contains("Start AI Menu", model.RecoveryText);
        Assert.False(model.CanTurnOnControl);
        Assert.True(model.RetryCommand.CanExecute(null));

        assistant.Then(Hello());
        await model.RetryCommand.ExecuteAsync(null);
        Assert.Equal(ControllerAvailability.Ready, model.Availability);
    }

    [Theory]
    [InlineData(PairedAiMenuServer.NotPairedCode, ControllerAvailability.NotPaired, "Pair")]
    [InlineData(PairedAiMenuServer.UntrustedServerCode, ControllerAvailability.UntrustedServer, "nothing was sent")]
    public async Task AnUnpairedOrUntrustedAiMenu_IsShownAsSuch_NotAsNotRunning(string code, ControllerAvailability expected, string recovery)
    {
        var (model, assistant, _) = Create();
        assistant.Then(new AssistantCallResult(AssistantCallKind.Unavailable, null, code));

        await model.ActivateAsync();

        Assert.Equal(expected, model.Availability);
        Assert.Contains(recovery, model.RecoveryText);
        Assert.True(model.RetryCommand.CanExecute(null));
    }

    [Fact]
    public async Task ControlOff_IsKnownLocally_AndTurningItOnIsTheOwnersClick()
    {
        var (model, assistant, turnedOn) = Create(enabled: false);

        await model.ActivateAsync();

        Assert.Equal(ControllerAvailability.ControlOff, model.Availability);
        Assert.Empty(assistant.Sent); // nothing is sent while control is off
        Assert.True(model.CanTurnOnControl);
        model.DraftText = "dock left";
        Assert.False(model.SubmitCommand.CanExecute(null));

        assistant.Then(Hello());
        await model.TurnOnControlCommand.ExecuteAsync(null);

        Assert.Equal(1, turnedOn());
        Assert.Equal(ControllerAvailability.Ready, model.Availability);
        Assert.True(model.SubmitCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task AnotherProtocolVersion_IsAVersionMismatch_AndNothingIsSubmitted(int version)
    {
        var (model, assistant, _) = Create();
        assistant.Then(Hello(version));

        await model.ActivateAsync();

        Assert.Equal(ControllerAvailability.VersionMismatch, model.Availability);
        Assert.Contains("Update both apps", model.RecoveryText);
        model.DraftText = "dock left";
        Assert.False(model.SubmitCommand.CanExecute(null));
    }

    [Fact]
    public async Task Submit_SendsTheOwnersWords_InTheUiLanguage_AndShowsTheReceiptWithUndo()
    {
        var (model, assistant, _) = Create();
        model.UiLanguage = ApplicationDisplayLanguage.Hebrew;
        model.DraftText = "  עגון שמאלה  ";
        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Applied, text: "עוגן לשמאל.")));

        await model.SubmitCommand.ExecuteAsync(null);

        var (_, operation, arguments) = assistant.Sent.Single();
        Assert.Equal(AssistantOperations.Submit, operation);
        Assert.Equal(new AssistantSubmitArguments("עגון שמאלה", AssistantLanguage.He), arguments);
        Assert.Equal("", model.DraftText);
        Assert.Equal([ControllerEntryKind.Instruction, ControllerEntryKind.Receipt], model.Entries.Select(entry => entry.Kind));
        var receipt = model.Entries[1];
        Assert.True(receipt.CanUndo);
        Assert.Equal(System.Windows.FlowDirection.RightToLeft, receipt.TextFlowDirection);
        Assert.Equal(System.Windows.FlowDirection.RightToLeft, model.UiFlowDirection);
    }

    [Theory]
    [InlineData("FloatingTools מעוגן לשמאל · מראה FloatingTools: כהה · לוח שנה פתוח ב-FloatingTools", System.Windows.FlowDirection.RightToLeft)]
    [InlineData("FloatingTools מעוגן לשמאל", System.Windows.FlowDirection.RightToLeft)]
    [InlineData("FloatingTools is docked left", System.Windows.FlowDirection.LeftToRight)]
    public void AHebrewReceiptThatOpensWithTheAppsName_IsStillRightToLeft(string text, System.Windows.FlowDirection expected) =>
        Assert.Equal(expected, new ControllerEntry(ControllerEntryKind.Receipt, text).TextFlowDirection);

    [Fact]
    public async Task WhileWorking_OnlyOneInstructionRuns_AndStopCancelsItById()
    {
        var (model, assistant, _) = Create();
        var pending = new TaskCompletionSource<AssistantCallResult>();
        assistant.Then(pending.Task);
        model.DraftText = "open notes and dock left";

        var running = model.SubmitCommand.ExecuteAsync(null);

        Assert.True(model.IsWorking);
        Assert.Equal("AI Menu is working…", model.StatusText);
        model.DraftText = "make it larger"; // the next draft can be written meanwhile
        Assert.False(model.SubmitCommand.CanExecute(null));
        Assert.False(model.NewConversationCommand.CanExecute(null));

        // FloatingTools' own endpoint ran a change for this instruction.
        model.OnActivity(new ControllerActivity(DateTimeOffset.Now, ControllerOperations.Dock, ControllerStatus.Succeeded, true));
        Assert.Equal("Applying in FloatingTools…", model.StatusText);

        await model.CancelCommand.ExecuteAsync(null);
        var submitted = assistant.Sent[0].RequestId;
        Assert.Equal(new AssistantCancelArguments(submitted), assistant.Sent[1].Arguments);

        pending.SetResult(Answered(AssistantStatus.Cancelled, receipt: Receipt(AssistantOutcome.Partial, text: "Opened Notes; stopped before docking.")));
        await running;

        Assert.False(model.IsWorking);
        Assert.Equal("make it larger", model.DraftText); // the new draft survives
        var receipt = model.Entries.Last();
        Assert.Equal(ControllerEntryKind.Problem, receipt.Kind); // partial is never shown as success
        Assert.True(receipt.CanUndo);                           // what was applied can still be undone
    }

    [Fact]
    public async Task NotSent_GivesTheInstructionBack()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left";
        assistant.Then(new AssistantCallResult(AssistantCallKind.Unavailable, null, "not_running"));

        await model.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("dock left", model.DraftText);
        Assert.Equal(ControllerAvailability.AiMenuNotRunning, model.Availability);
        Assert.StartsWith("Not sent", model.Entries.Last().Text);
    }

    [Fact]
    public async Task AnUnknownOutcome_IsSaidPlainly_AndNeverResent()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left";
        assistant.Then(new AssistantCallResult(AssistantCallKind.UnknownOutcome, null, "connection_lost"));

        await model.SubmitCommand.ExecuteAsync(null);

        Assert.Single(assistant.Sent);
        Assert.Equal("", model.DraftText);
        Assert.Contains("may or may not", model.Entries.Last().Text);
        Assert.Contains("not sent again", model.Entries.Last().Text);
    }

    [Fact]
    public async Task AClarificationsChoice_IsTheNextInstruction_AndChoicesAreUsedOnce()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "make it bigger";
        assistant.Then(Answered(AssistantStatus.Clarification,
            clarification: new AssistantClarification("Bigger panel or bigger zoom?", ["Larger panel", "Zoom in"])));

        await model.SubmitCommand.ExecuteAsync(null);
        var question = model.Entries.Last();
        Assert.Equal(ControllerEntryKind.Question, question.Kind);
        Assert.True(question.HasLiveOptions);

        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Applied, text: "Panel size: Large.")));
        await model.ChooseCommand.ExecuteAsync("Larger panel");

        Assert.Equal(new AssistantSubmitArguments("Larger panel", AssistantLanguage.En), assistant.Sent[1].Arguments);
        Assert.False(question.HasLiveOptions);
    }

    [Fact]
    public async Task AnotherAppRequest_IsAPlainRefusal_WithoutUndo()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "change AI Menu's theme";
        assistant.Then(Answered(AssistantStatus.Refused, code: "out_of_scope",
            answer: "From the Controller I only change FloatingTools; nothing was changed."));

        await model.SubmitCommand.ExecuteAsync(null);

        var answer = model.Entries.Last();
        Assert.Equal(ControllerEntryKind.Notice, answer.Kind);
        Assert.False(answer.CanUndo);
    }

    [Fact]
    public async Task Undo_UsesTheReceiptsHandle_AndKeepsItOnlyWhileSomethingRemains()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left and dark mode";
        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Applied)));
        await model.SubmitCommand.ExecuteAsync(null);
        var receipt = model.Entries.Last();

        // A manual change conflicted with the newest step: part was put back, the rest stays undoable.
        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.PartiallyUndone, text: "Put back 1 of 2.")));
        await model.UndoCommand.ExecuteAsync(receipt);

        Assert.Equal(new AssistantUndoArguments(UndoHandle, AssistantLanguage.En), assistant.Sent[1].Arguments);
        Assert.True(receipt.CanUndo);
        Assert.Equal(ControllerEntryKind.Problem, model.Entries.Last().Kind);

        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Undone, undoId: null, text: "Put back.")));
        await model.UndoCommand.ExecuteAsync(receipt);

        Assert.False(receipt.CanUndo);
        Assert.Equal(ControllerEntryKind.Receipt, model.Entries.Last().Kind);
    }

    [Fact]
    public async Task AnUndoWithAnUnknownOutcome_IsNotOfferedAgain()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left";
        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Applied)));
        await model.SubmitCommand.ExecuteAsync(null);
        var receipt = model.Entries.Last();

        assistant.Then(new AssistantCallResult(AssistantCallKind.UnknownOutcome, null, "timeout"));
        await model.UndoCommand.ExecuteAsync(receipt);

        Assert.False(receipt.CanUndo);
        Assert.Contains("not sent again", model.Entries.Last().Text);
    }

    [Fact]
    public async Task NewConversation_ResetsAiMenusConversation_AndClearsTheLines()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left";
        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Applied)));
        await model.SubmitCommand.ExecuteAsync(null);

        await model.NewConversationCommand.ExecuteAsync(null);

        Assert.Equal(AssistantOperations.Reset, assistant.Sent.Last().Operation);
        Assert.Empty(model.Entries);
    }

    [Fact]
    public async Task ProviderProblems_AreExplainedWithoutDetail()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left";
        assistant.Then(Answered(AssistantStatus.Failed, code: "provider_credentials"));

        await model.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("AI Menu's model has no valid key. Check AI Menu's settings.", model.Entries.Last().Text);
    }

    [Fact]
    public async Task AnOverlongInstruction_IsNotSent()
    {
        var (model, assistant, _) = Create();
        model.DraftText = new string('a', AssistantProtocol.MaximumTextLength + 1);

        await model.SubmitCommand.ExecuteAsync(null);

        Assert.Empty(assistant.Sent);
        Assert.Equal(ControllerEntryKind.Problem, model.Entries.Single().Kind);
    }

    [Fact]
    public void Labels_FollowTheApplicationLanguage()
    {
        var (model, _, _) = Create();
        Assert.Equal("Send", model.SendText);
        model.UiLanguage = ApplicationDisplayLanguage.Hebrew;
        Assert.Equal("שליחה", model.SendText);
        Assert.Equal(System.Windows.FlowDirection.RightToLeft, model.UiFlowDirection);
    }

    [Theory]
    [InlineData(AssistantAccessCodes.ClientNotAllowed)]
    [InlineData(AssistantAccessCodes.UnknownClient)]
    public async Task AFloatingToolsAiMenuHasNotAllowed_SaysWhereToAllowIt_AndRetryAsksAgain(string code)
    {
        var (model, assistant, _) = Create();
        assistant.Then(Answered(AssistantStatus.Refused, code));

        await model.ActivateAsync();

        Assert.Equal(ControllerAvailability.NotAllowedByAiMenu, model.Availability);
        Assert.Contains("Settings → FloatingTools", model.RecoveryText);
        Assert.Contains("Allow", model.RecoveryText);
        Assert.False(model.CanTurnOnControl);
        Assert.True(model.RetryCommand.CanExecute(null));
        model.UiLanguage = ApplicationDisplayLanguage.Hebrew;
        Assert.Contains("הגדרות ← FloatingTools", model.RecoveryText);

        assistant.Then(Hello());
        await model.RetryCommand.ExecuteAsync(null);
        Assert.Equal(ControllerAvailability.Ready, model.Availability);
    }

    [Fact]
    public async Task AnInstructionAiMenuRefusesBeforeRunning_IsOfferedAgain_WithTheWayToAllowIt()
    {
        var (model, assistant, _) = Create();
        assistant.Then(Hello());
        await model.ActivateAsync();
        // The owner forgot this FloatingTools in AI Menu meanwhile.
        assistant.Then(Answered(AssistantStatus.Refused, AssistantAccessCodes.ClientNotAllowed));
        model.DraftText = "dock left";

        await model.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(ControllerAvailability.NotAllowedByAiMenu, model.Availability);
        Assert.Equal(ControllerEntryKind.Problem, model.Entries.Last().Kind);
        Assert.Equal("Not sent: AI Menu hasn't allowed this FloatingTools.", model.Entries.Last().Text);
        Assert.Contains("Settings → FloatingTools", model.RecoveryText); // what to do, once, in the recovery strip
        Assert.Equal("dock left", model.DraftText);
        Assert.False(model.IsWorking);
    }

    [Fact]
    public async Task TooManyInstructions_IsAPauseNotAFailure_AndTheInstructionIsOfferedAgain()
    {
        var (model, assistant, _) = Create();
        assistant.Then(Hello());
        await model.ActivateAsync();
        assistant.Then(Answered(AssistantStatus.Busy, AssistantAccessCodes.RateLimited));
        model.DraftText = "dock left";

        await model.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(ControllerAvailability.Ready, model.Availability);
        Assert.Contains("Try again in a minute", model.Entries.Last().Text);
        Assert.Equal("dock left", model.DraftText);
    }

    [Fact]
    public async Task AccessOffInAiMenu_IsTheNotRunningRecovery_WhichNamesBothCauses()
    {
        var (model, assistant, _) = Create();
        assistant.Then(Answered(AssistantStatus.Unavailable, AssistantAccessCodes.IntegrationOff));

        await model.ActivateAsync();

        Assert.Equal(ControllerAvailability.AiMenuNotRunning, model.Availability);
        Assert.Contains("FloatingTools access is off in AI Menu", model.RecoveryText);
    }

    [Fact]
    public async Task AnUndoAiMenuRefusesBeforeRunning_KeepsItsHandle()
    {
        var (model, assistant, _) = Create();
        model.DraftText = "dock left";
        assistant.Then(Answered(AssistantStatus.Completed, receipt: Receipt(AssistantOutcome.Applied)));
        await model.SubmitCommand.ExecuteAsync(null);
        var receipt = model.Entries.Last();

        assistant.Then(Answered(AssistantStatus.Refused, AssistantAccessCodes.ClientNotAllowed));
        await model.UndoCommand.ExecuteAsync(receipt);

        Assert.True(receipt.CanUndo); // nothing ran: Undo still works once allowed again
        Assert.Equal(ControllerAvailability.NotAllowedByAiMenu, model.Availability);
        Assert.Equal("Not undone: AI Menu hasn't allowed this FloatingTools.", model.Entries.Last().Text);
    }

    // ------------------------------------------------------------------ approvals (protocol v3)

    private sealed class RecordingClipboard : IClipboardService
    {
        public string? Text { get; private set; }

        public void SetText(string text) => Text = text;
    }

    private static (ControllerToolViewModel Model, ScriptedAssistant Assistant, ControllerApprovals Approvals, RecordingClipboard Clipboard) CreateWithApprovals()
    {
        var assistant = new ScriptedAssistant();
        var approvals = new ControllerApprovals { Timeout = TimeSpan.FromSeconds(30) };
        var clipboard = new RecordingClipboard();
        var model = new ControllerToolViewModel(assistant, () => true, () => { })
        {
            Approvals = approvals,
            Instruction = new ControllerInstructionScope(),
            Clipboard = clipboard,
        };
        return (model, assistant, approvals, clipboard);
    }

    private static ControllerApprovalRequest Request(bool canAlwaysAllow = true) =>
        new([new ControllerApprovalItem(ControllerPermissionCategory.ItemCreate, ControllerOperations.NotesAppend,
            "Add text to the end of “Journal”", "הוספת טקסט בסוף „Journal”", "milk, חלב")], canAlwaysAllow, @"C:\Apps\AiMenu.exe");

    [Fact]
    public async Task Approval_IsShownInTheConversation_AndAnsweredOnceByTheOwner()
    {
        var (model, _, approvals, _) = CreateWithApprovals();
        ControllerEntry? shown = null;
        model.ApprovalShown += (_, entry) => shown = entry;

        var asking = approvals.AskAsync(Request());
        var entry = Assert.Single(model.Entries);

        Assert.Same(entry, shown);
        Assert.True(entry.IsApprovalPending);
        Assert.Contains("“milk, חלב”", entry.Text, StringComparison.Ordinal);
        Assert.True(model.AnswerApproval(entry, ControllerApprovalAnswer.AllowOnce));
        Assert.False(model.AnswerApproval(entry, ControllerApprovalAnswer.Deny)); // answered once
        Assert.Equal((ControllerApprovalAnswer.AllowOnce, false), await asking);
        Assert.False(entry.IsApprovalPending);
        Assert.Equal("Allowed this time.", entry.ApprovalOutcome);
    }

    [Fact]
    public async Task Approval_WithoutAlwaysAllow_RefusesThatAnswer()
    {
        var (model, _, approvals, _) = CreateWithApprovals();

        var asking = approvals.AskAsync(Request(canAlwaysAllow: false));
        var entry = Assert.Single(model.Entries);

        Assert.False(model.AnswerApproval(entry, ControllerApprovalAnswer.AlwaysAllow));
        Assert.True(entry.IsApprovalPending);
        Assert.True(model.AnswerApproval(entry, ControllerApprovalAnswer.Deny));
        Assert.Equal((ControllerApprovalAnswer.Deny, false), await asking);
        Assert.Equal("Declined; nothing was done.", entry.ApprovalOutcome);
    }

    [Fact]
    public async Task Approval_StillOpenWhenTheInstructionEnds_IsDeclined()
    {
        var (model, assistant, approvals, _) = CreateWithApprovals();
        assistant.Then(Hello());
        await model.ActivateAsync();
        var reply = new TaskCompletionSource<AssistantCallResult>();
        assistant.Then(reply.Task);
        model.DraftText = "add milk to my last note";

        var running = model.SubmitCommand.ExecuteAsync(null);
        Assert.True(model.Instruction!.IsActive);
        var asking = approvals.AskAsync(Request());
        reply.SetResult(Answered(AssistantStatus.Completed, answer: "Stopped."));
        await running;

        Assert.False(model.Instruction.IsActive);
        Assert.Equal((ControllerApprovalAnswer.Deny, false), await asking);
        var approval = Assert.Single(model.Entries, entry => entry.IsApproval);
        Assert.Equal("The instruction ended; nothing was done.", approval.ApprovalOutcome);
    }

    // ------------------------------------------------------------------ copying

    [Fact]
    public async Task Copy_OneMessage_TheConversation_OrTheChosenOnes_InOrder()
    {
        var (model, assistant, _, clipboard) = CreateWithApprovals();
        assistant.Then(Hello());
        await model.ActivateAsync();
        assistant.Then(Answered(AssistantStatus.Completed, answer: "Docked right. עגנתי ימינה."));
        model.DraftText = "זוז ימינה";
        await model.SubmitCommand.ExecuteAsync(null);
        assistant.Then(Answered(AssistantStatus.Completed, answer: "Light."));
        model.DraftText = "what theme?";
        await model.SubmitCommand.ExecuteAsync(null);
        var nl = Environment.NewLine;

        model.CopyEntryCommand.Execute(model.Entries[1]);
        Assert.Equal("Docked right. עגנתי ימינה.", clipboard.Text);

        model.CopyConversationCommand.Execute(null);
        Assert.Equal($"אני: זוז ימינה{nl}{nl}AI Menu: Docked right. עגנתי ימינה.{nl}{nl}Me: what theme?{nl}{nl}AI Menu: Light.", clipboard.Text);

        // Chosen out of order, copied oldest first.
        model.StartSelectingCommand.Execute(model.Entries[3]);
        model.Entries[0].IsSelected = true;
        model.SelectionChanged();
        Assert.Equal(2, model.SelectedCount);
        Assert.Equal("2 selected", model.SelectionText);
        model.CopySelectedCommand.Execute(null);
        Assert.Equal($"אני: זוז ימינה{nl}{nl}AI Menu: Light.", clipboard.Text);

        model.SelectAllCommand.Execute(null);
        Assert.Equal(4, model.SelectedCount);
        model.StopSelectingCommand.Execute(null);
        Assert.False(model.IsSelecting);
        Assert.Equal(0, model.SelectedCount);
    }

    // ------------------------------------------------------------------ conversation copy and Notes

    private sealed class RecordingHandoff : IToolHandoff
    {
        public NoteHandoffTarget? LastOpenedNote { get; init; }
        public List<(string Text, NotesContentKind Kind, Guid? AppendTo)> Added { get; } = [];
        public bool Fails { get; init; }

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, NotesContentKind kind, Guid? appendTo, CancellationToken cancellationToken = default)
        {
            Added.Add((text, kind, appendTo));
            return Task.FromResult(Fails
                ? OperationResult<Guid>.Failure(OperationStatus.Failed, "The note could not be saved.", "not_saved")
                : OperationResult<Guid>.Success(appendTo ?? Guid.NewGuid()));
        }

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default) => AddToNotesAsync(text, NotesContentKind.PlainText, null, cancellationToken);
        public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static async Task<(ControllerToolViewModel Model, RecordingHandoff Handoff)> Conversation(RecordingHandoff? handoff = null)
    {
        handoff ??= new RecordingHandoff { LastOpenedNote = new NoteHandoffTarget(Guid.NewGuid(), "Journal") };
        var assistant = new ScriptedAssistant();
        var model = new ControllerToolViewModel(assistant, () => true, () => { })
        {
            Approvals = new ControllerApprovals { Timeout = TimeSpan.FromSeconds(30) },
            Instruction = new ControllerInstructionScope(),
            Clipboard = new RecordingClipboard(),
            Handoff = handoff,
        };
        assistant.Then(Hello());
        await model.ActivateAsync();
        assistant.Then(Answered(AssistantStatus.Completed, answer: "**Beautiful** means:\n\n- יפה"));
        model.DraftText = "what does beautiful mean?";
        await model.SubmitCommand.ExecuteAsync(null);
        assistant.Then(Answered(AssistantStatus.Completed, answer: "Done."));
        model.DraftText = "תעביר את השיחה לפתק";
        await model.SubmitCommand.ExecuteAsync(null);
        return (model, handoff);
    }

    [Fact]
    public async Task Transcript_ComesFromTheShownMessages_ForEachScope()
    {
        var (model, _) = await Conversation();

        var all = model.Transcript(ControllerConversationScope.All)!;
        Assert.Equal(4, all.Messages);
        Assert.Equal(
            "# Controller conversation (exact copy)\n\n**Me:** what does beautiful mean?\n\n**AI Menu:** **Beautiful** means:\n\n- יפה\n\n" +
            "**אני:** תעביר את השיחה לפתק\n\n**AI Menu:** Done.",
            all.Markdown);

        var last = model.Transcript(ControllerConversationScope.LastAnswer)!;
        Assert.Equal(1, last.Messages);
        Assert.Equal("Done.", last.Markdown);

        Assert.Null(model.Transcript(ControllerConversationScope.Selected));
        model.StartSelectingCommand.Execute(model.Entries[1]);
        Assert.Equal("**Beautiful** means:\n\n- יפה", model.Transcript(ControllerConversationScope.Selected)!.Markdown);
    }

    [Fact]
    public async Task Transcript_HasNoAnswerToGive_WhenAiMenuHasNotAnswered()
    {
        var model = new ControllerToolViewModel(new ScriptedAssistant(), () => true, () => { });
        Assert.Null(model.Transcript(ControllerConversationScope.All));
        Assert.Null(model.Transcript(ControllerConversationScope.LastAnswer));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task AddToNotes_OneMessage_TheConversation_OrTheChosenOnes_UsesTheSharedDestinations()
    {
        var (model, handoff) = await Conversation();
        Assert.True(model.CanAddToNotes);

        // One answer, to a new note: its Markdown, read by the Notes importer.
        await model.Entries[1].NotesDestination!.AddToNotesAsync(null);
        Assert.Equal(("**Beautiful** means:\n\n- יפה", NotesContentKind.Markdown, (Guid?)null), handoff.Added[^1]);

        // The whole conversation, to the note opened last.
        Assert.Equal("Journal", model.ConversationNotesDestination!.LastOpenedNote!.Title);
        await model.ConversationNotesDestination.AddToNotesAsync(handoff.LastOpenedNote!.Id);
        Assert.StartsWith("# Controller conversation (exact copy)", handoff.Added[^1].Text, StringComparison.Ordinal);
        Assert.Equal(handoff.LastOpenedNote.Id, handoff.Added[^1].AppendTo);

        // Chosen ones, oldest first.
        model.StartSelectingCommand.Execute(model.Entries[2]);
        model.Entries[0].IsSelected = true;
        await model.SelectedNotesDestination!.AddToNotesAsync(null);
        Assert.Equal("# Controller conversation (exact copy)\n\n**Me:** what does beautiful mean?\n\n**אני:** תעביר את השיחה לפתק", handoff.Added[^1].Text);
    }

    [Fact]
    public async Task AddToNotes_ThatFails_SaysSo_InTheConversation()
    {
        var (model, _) = await Conversation(new RecordingHandoff { Fails = true });

        await model.ConversationNotesDestination!.AddToNotesAsync(null);

        var problem = model.Entries[^1];
        Assert.Equal(ControllerEntryKind.Problem, problem.Kind);
        Assert.Equal("Not added to Notes: The note could not be saved.", problem.Text);
    }

    [Fact]
    public void AddToNotes_IsNotOffered_WithoutNotes()
    {
        var model = new ControllerToolViewModel(new ScriptedAssistant(), () => true, () => { }) { Handoff = UnavailableToolHandoff.Instance };
        Assert.False(model.CanAddToNotes);
        Assert.Null(model.ConversationNotesDestination);
        Assert.Null(model.SelectedNotesDestination);
    }

    [Fact]
    public async Task TheConversation_KeepsTheNewestMessages_WithinItsLimit()
    {
        var assistant = new ScriptedAssistant();
        var model = new ControllerToolViewModel(assistant, () => true, () => { });
        assistant.Then(Hello());
        await model.ActivateAsync();
        for (var turn = 0; turn < ControllerToolViewModel.MaximumEntries; turn++)
        {
            assistant.Then(Answered(AssistantStatus.Completed, answer: "answer " + turn));
            model.DraftText = "question " + turn;
            await model.SubmitCommand.ExecuteAsync(null);
        }

        Assert.Equal(ControllerToolViewModel.MaximumEntries, model.Entries.Count);
        Assert.Equal("answer " + (ControllerToolViewModel.MaximumEntries - 1), model.Transcript(ControllerConversationScope.LastAnswer)!.Markdown);
        Assert.Equal(ControllerToolViewModel.MaximumEntries, model.Transcript(ControllerConversationScope.All)!.Messages);
    }

    [Fact]
    public async Task APlanAiMenuRefusedItself_SaysNothingWasSent()
    {
        var (model, assistant, _) = Create();
        assistant.Then(Hello());
        await model.ActivateAsync();
        assistant.Then(Answered(AssistantStatus.Refused, code: "invalid_plan"));
        model.DraftText = "open my last note";

        await model.SubmitCommand.ExecuteAsync(null);

        var notice = model.Entries[^1];
        Assert.Equal(ControllerEntryKind.Notice, notice.Kind);
        Assert.Equal("AI Menu couldn't turn that into a valid FloatingTools action, so nothing was sent or changed. Try wording it another way.", notice.Text);
    }
}
