using System.Globalization;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.Services.Controller;

/// <summary>What a controller request did, for the Controller section of Settings (no content, no arguments).</summary>
public sealed record ControllerActivity(DateTimeOffset At, string Operation, ControllerStatus Status, bool Changed, string? Code = null);

/// <summary>
/// Runs parsed Controller requests through the application operations, on the UI thread, one at
/// a time. For a change it reads the state before, checks the caller's expected current value
/// against it (in the same UI-thread step as the change, so nothing can change in between),
/// runs the operation, reads the state again and reports what really changed, whether it was
/// saved, and the request that would put it back.
///
/// Before anything runs, every operation of the request is authorized as a whole
/// (docs/controller-permissions.md): the owner's policy for its category (Allow, Ask, Deny, or
/// unavailable), instruction binding for content and item operations (only during the owner's
/// own instruction from the Controller tool, and only for the AI Menu process carrying it out),
/// and one approval in the Controller tool for whatever is set to Ask. Nothing in the request can
/// grant itself anything; refusals change nothing.
///
/// Refused here whatever the caller says: everything while Controller access is off; redoing a
/// deletion (an item history's redo deletes again); deleting, credentials and files.
/// </summary>
public sealed class ControllerDispatcher
{
    /// <summary>The most text one request may add or send (the request frame is 16 KiB).</summary>
    public const int MaximumTextLength = 4000;

    public const int MaximumTitleLength = 200;

    /// <summary>The most note text notes.read gives (content disclosure, stage-gated).</summary>
    public const int MaximumReadCharacters = 4000;

    public const int MaximumCalendarDays = 31;
    public const int MaximumCalendarEvents = 50;

    private readonly ApplicationOperations _operations;
    private readonly Func<ApplicationLanguageMode> _applicationLanguage;
    private readonly Func<bool> _isEnabled;
    private readonly string _appVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ControllerDispatcher(
        ApplicationOperations operations,
        Func<ApplicationLanguageMode> applicationLanguage,
        Func<bool> isEnabled,
        string appVersion)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _applicationLanguage = applicationLanguage ?? throw new ArgumentNullException(nameof(applicationLanguage));
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _appVersion = appVersion ?? throw new ArgumentNullException(nameof(appVersion));
    }

    /// <summary>The tools' own operations (null: only windows, navigation, appearance and history).</summary>
    public IControllerWorkspace? Workspace { get; init; }

    /// <summary>The owner's policies. Null: the defaults, nothing saved (tests and compositions without settings).</summary>
    public ControllerPermissions Permissions { get; init; } = new(new ControllerSettings(), () => { });

    /// <summary>Approvals in the Controller tool (without a listener, nothing that needs approval can run).</summary>
    public ControllerApprovals Approvals { get; init; } = new();

    /// <summary>The owner's running instruction (instruction-bound operations need it).</summary>
    public ControllerInstructionScope Instruction { get; init; } = new();

    /// <summary>Today in the owner's time zone (calendar dates are local days).</summary>
    public Func<DateOnly> Today { get; init; } = () => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>Raised (on the UI thread) after every request that reached an operation.</summary>
    public event Action<ControllerActivity>? Activity;

    public TimeSpan QueueTimeout { get; init; } = ControllerProtocol.QueueTimeout;

    /// <summary>Runs a request from an unknown peer (no instruction-bound operation can run). Call on the UI thread.</summary>
    public Task<ControllerResponse> ExecuteAsync(ParsedControllerRequest request) => ExecuteAsync(request, ControllerPeer.Unknown);

    /// <summary>Runs a request from <paramref name="peer"/>, as Windows reported the pipe client. Call on the UI thread.</summary>
    public async Task<ControllerResponse> ExecuteAsync(ParsedControllerRequest request, ControllerPeer peer)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_isEnabled())
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, "controller_disabled",
                "AI Menu control is turned off in FloatingTools Settings.");
        if (!await _gate.WaitAsync(QueueTimeout))
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Busy, "controller_busy",
                "FloatingTools is still finishing an earlier request.");
        try
        {
            // Turned off while this request waited.
            if (!_isEnabled())
                return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, "controller_disabled",
                    "AI Menu control is turned off in FloatingTools Settings.");
            if (_operations.Navigation is null || _operations.Window is null || _operations.Appearance is null || _operations.Items is null)
                return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Unavailable, "starting", "FloatingTools is still starting.");

            var steps = request.Arguments is ParsedBatch parsedBatch ? parsedBatch.Steps : [request];
            var (refusal, notes) = await AuthorizeAsync(request, steps, peer);
            if (refusal is not null)
            {
                // Refused before anything ran: recorded too (operation and code only), for Settings.
                Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, refusal.Status, false, refusal.Code));
                return refusal;
            }
            if (request.Arguments is ParsedBatch batch) return await RunBatchAsync(request, batch, notes);
            var response = await RunAsync(request, notes, null);
            Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, response.Response.Status, response.Response.Changed, response.Response.Code));
            return response.Response;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ------------------------------------------------------------------ authorization

    /// <summary>
    /// Decides the whole request before any of it runs: categories, instruction binding, the
    /// notes it names (found in FloatingTools, so a title never leaves it), then one approval for
    /// everything set to Ask. Returns a refusal, or the notes each step resolved to.
    /// </summary>
    private async Task<(ControllerResponse? Refusal, Dictionary<int, Resolved> Notes)> AuthorizeAsync(
        ParsedControllerRequest request, IReadOnlyList<ParsedControllerRequest> steps, ControllerPeer peer)
    {
        var notes = new Dictionary<int, Resolved>();
        var asks = new List<ControllerApprovalItem>();
        var clientPath = Instruction.Covers(peer) ? peer.ImagePath ?? Instruction.ServerPath : null;
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (ControllerOperations.Category(step.Operation) is not { } category) continue;
            var policy = Permissions.PolicyFor(category);
            if (policy == ControllerPermissionPolicy.Unavailable)
                return (Refuse(request, ControllerStatus.Denied, "stage_gated", "That kind of operation is not available from the Controller yet."), notes);
            if (policy == ControllerPermissionPolicy.Deny)
                return (Refuse(request, ControllerStatus.Denied, "permission_denied", "The owner does not allow that kind of operation."), notes);
            if (ControllerPermissions.NeedsInstruction(category) && !Instruction.Covers(peer))
                return (Refuse(request, ControllerStatus.Denied, "instruction_required",
                    "This runs only while the owner's own instruction from FloatingTools' Controller is being carried out."), notes);
            if (Workspace is null && IsWorkspaceOperation(step.Operation))
                return (Refuse(request, ControllerStatus.Unavailable, "starting", "FloatingTools is still starting."), notes);

            NoteHandoffTarget? note = null;
            var (target, title) = step.Arguments switch
            {
                NoteTargetArguments t => (t.Note, t.Title),
                NoteAppendArguments a => (a.Note, a.Title),
                ConversationNoteArguments { Note: { } c } n => (c, n.Title),
                _ => ((ControllerNoteTarget?)null, (string?)null),
            };
            if (target is { } named)
            {
                var found = Workspace!.FindNote(named, title);
                if (!found.Succeeded || found.Value is null)
                {
                    var (status, code) = Map(OperationResult<bool>.Failure(found.Status, found.Message ?? "No such note.", found.FailureCode));
                    return (Refuse(request, status, code, found.Message ?? "No such note."), notes);
                }

                note = found.Value;
            }

            // The conversation's messages, taken now: what the owner approves is what is used.
            ControllerTranscript? transcript = null;
            if (step.Arguments is ConversationArguments or ConversationNoteArguments)
            {
                var scope = step.Arguments is ConversationArguments c ? c.Scope : ((ConversationNoteArguments)step.Arguments).Scope;
                transcript = Workspace!.Transcript(scope);
                if (transcript is null)
                    return (Refuse(request, ControllerStatus.NothingToDo, scope switch
                    {
                        ControllerConversationScope.Selected => "no_selection",
                        ControllerConversationScope.LastAnswer => "no_answer",
                        _ => "nothing_to_copy",
                    }, "There are no such messages in the Controller conversation."), notes);
                if (step.Arguments is ConversationNoteArguments && transcript.Markdown.Length > ApplicationToolHandoff.MaximumHandoffLength)
                    return (Refuse(request, ControllerStatus.InvalidInput, "too_long", "The conversation is too long for one note."), notes);
            }

            if (note is not null || transcript is not null) notes[index] = new Resolved(note, transcript);

            if (policy == ControllerPermissionPolicy.Ask || !Permissions.AllowsWithoutAsking(category, clientPath))
                asks.Add(Describe(step, category, index, notes));
        }

        if (asks.Count == 0) return (null, notes);
        var approval = new ControllerApprovalRequest(asks, asks.All(item => Permissions.CanAlwaysAllow(item.Category)), clientPath);
        var (answer, timedOut) = await Approvals.AskAsync(approval);
        switch (answer)
        {
            case null:
                return (Refuse(request, ControllerStatus.Unavailable, "approval_unavailable", "FloatingTools' Controller tool could not ask the owner."), notes);
            case ControllerApprovalAnswer.Deny:
                return (Refuse(request, ControllerStatus.Denied, timedOut ? "approval_timeout" : "approval_declined",
                    timedOut ? "The owner did not answer in time." : "The owner declined."), notes);
            case ControllerApprovalAnswer.AlwaysAllow:
                Permissions.AlwaysAllow(asks.Select(item => item.Category), clientPath);
                break;
        }

        // The owner may have stopped the instruction while the approval was open.
        if (asks.Any(item => ControllerPermissions.NeedsInstruction(item.Category)) && !Instruction.Covers(peer))
            return (Refuse(request, ControllerStatus.Denied, "instruction_required", "The instruction ended before the approval."), notes);
        return (null, notes);
    }

    private static bool IsWorkspaceOperation(string operation) => operation is ControllerOperations.SettingsRead or ControllerOperations.PageOpen
        or ControllerOperations.ShortcutSet or ControllerOperations.NotesOpen or ControllerOperations.NotesCreate or ControllerOperations.NotesAppend
        or ControllerOperations.NotesRead or ControllerOperations.CalendarShowDate or ControllerOperations.CalendarAddEvent
        or ControllerOperations.CalendarRead or ControllerOperations.QuickChatNew or ControllerOperations.QuickChatDraft
        or ControllerOperations.TranslationPrepare or ControllerOperations.TranslationTranslate or ControllerOperations.TextCaptureStart
        or ControllerOperations.ConversationCopy or ControllerOperations.ConversationToNote;

    /// <summary>What the owner is asked to approve, in FloatingTools' own words (the text shown is the text that will be used).</summary>
    private ControllerApprovalItem Describe(ParsedControllerRequest step, ControllerPermissionCategory category, int index, IReadOnlyDictionary<int, Resolved> notes)
    {
        string Title() => notes.TryGetValue(index, out var resolved) && resolved.Note is { } note ? note.Title : string.Empty;
        var transcript = notes.TryGetValue(index, out var found) ? found.Transcript : null;
        var count = transcript?.Messages ?? 0;
        var preview = transcript is null ? null : transcript.PlainText;
        var provider = step.Operation == ControllerOperations.TranslationTranslate && Workspace?.AiModels().Routes.FirstOrDefault(r => r.Purpose == "translation") is { } route
            ? $"{route.Provider} · {route.Model}" : null;
        var (english, hebrew, detail) = (step.Operation, step.Arguments) switch
        {
            (ControllerOperations.NotesOpen, _) => ($"Open the note “{Title()}”", $"פתיחת הפתק „{Title()}”", (string?)null),
            (ControllerOperations.NotesCreate, NoteCreateArguments a) => ("Create a new note", "יצירת פתק חדש", a.Text),
            (ControllerOperations.NotesAppend, NoteAppendArguments { TextFromStep: { } from }) =>
                ($"Add the translation from step {from} to the end of “{Title()}”", $"הוספת התרגום משלב {from} בסוף „{Title()}”", null),
            (ControllerOperations.NotesAppend, NoteAppendArguments a) => ($"Add text to the end of “{Title()}”", $"הוספת טקסט בסוף „{Title()}”", a.Text),
            (ControllerOperations.NotesRead, _) => ($"Share the note “{Title()}” with AI Menu and its AI provider", $"שיתוף הפתק „{Title()}” עם AI Menu וספק ה-AI שלו", null),
            (ControllerOperations.CalendarAddEvent, CalendarEventArguments a) => ($"Add an event on {a.Date}", $"הוספת אירוע ב-{a.Date}", a.Text),
            (ControllerOperations.CalendarRead, CalendarRangeArguments a) => ($"Share calendar events {a.From}–{a.To} with AI Menu and its AI provider",
                $"שיתוף אירועי לוח השנה {a.From}–{a.To} עם AI Menu וספק ה-AI שלו", null),
            (ControllerOperations.QuickChatNew, _) => ("Start a new Quick Chat conversation", "פתיחת שיחה חדשה בצ'אט המהיר", null),
            (ControllerOperations.QuickChatDraft, TextArguments a) => ("Put a draft in Quick Chat (not sent)", "הכנת טיוטה בצ'אט המהיר (לא נשלחת)", a.Text),
            (ControllerOperations.TranslationPrepare, TextArguments a) => ("Put text in Translation (not translated yet)", "הכנסת טקסט לתרגום (עוד לא מתורגם)", a.Text),
            (ControllerOperations.ConversationCopy, _) => ($"Copy {count} message(s) of this conversation to the clipboard", $"העתקת {count} הודעות מהשיחה הזאת ללוח", preview),
            (ControllerOperations.ConversationToNote, ConversationNoteArguments { Note: null }) =>
                ($"Put {count} message(s) of this conversation in a new note (exact copy)", $"הכנסת {count} הודעות מהשיחה הזאת לפתק חדש (העתק מדויק)", preview),
            (ControllerOperations.ConversationToNote, _) =>
                ($"Add {count} message(s) of this conversation to the end of “{Title()}” (exact copy)", $"הוספת {count} הודעות מהשיחה הזאת בסוף „{Title()}” (העתק מדויק)", preview),
            (ControllerOperations.TranslationTranslate, TranslateArguments { Language: { } language } a) => (
                provider is null ? $"Translate into {language} (sends the text to the translation provider)" : $"Translate into {language} with {provider} (sends the text to the provider)",
                provider is null ? $"תרגום ל-{language} (הטקסט נשלח לספק התרגום)" : $"תרגום ל-{language} עם {provider} (הטקסט נשלח לספק)", a.Text),
            (ControllerOperations.TranslationTranslate, TranslateArguments a) => (
                provider is null ? "Translate (sends the text to the translation provider)" : $"Translate with {provider} (sends the text to the provider)",
                provider is null ? "תרגום (הטקסט נשלח לספק התרגום)" : $"תרגום עם {provider} (הטקסט נשלח לספק)", a.Text),
            _ => (step.Operation, step.Operation, null),
        };
        if (detail is { Length: > 280 }) detail = detail[..280] + "…";
        return new ControllerApprovalItem(category, step.Operation, english, hebrew, detail);
    }

    private static ControllerResponse Refuse(ParsedControllerRequest request, ControllerStatus status, string code, string message) =>
        ControllerRequestParser.Error(request.RequestId, status, code, message) with { Steps = request.Arguments is ParsedBatch ? [] : null };

    // ------------------------------------------------------------------ running

    /// <summary>
    /// Runs a batch while holding the one queue slot, so no other controller request can come
    /// between its steps. The caller's expectation is checked against the state before step 1
    /// (nothing runs on a mismatch). Each step runs exactly as a request of its own would: its own
    /// expectation, its own state check after acting and its own inverse. The first step that does
    /// not succeed stops the batch; the steps after it are not run. Nothing is retried or rolled
    /// back here: the caller decides, with the per-step inverses, what to put back. Text a step
    /// produces (a translation) stays in FloatingTools and is handed to the step that names it.
    /// </summary>
    private async Task<ControllerResponse> RunBatchAsync(ParsedControllerRequest request, ParsedBatch batch, IReadOnlyDictionary<int, Resolved> notes)
    {
        var before = Capture();
        if (batch.Expected is { } expected && Mismatch(expected, before) is { } mismatch)
            return Respond(request, ControllerStatus.Conflict, "state_changed", mismatch, before, before, null) with { Steps = [] };

        var results = new List<ControllerStepResult>(batch.Steps.Count);
        var produced = new Dictionary<int, string>();
        ControllerResponse? failed = null;
        for (var index = 0; index < batch.Steps.Count; index++)
        {
            var step = batch.Steps[index];
            var stepNotes = notes.TryGetValue(index, out var resolved) ? new Dictionary<int, Resolved> { [0] = resolved } : [];
            var run = await RunAsync(step, stepNotes, produced);
            if (run.Produced is { } text) produced[index + 1] = text;
            var response = run.Response;
            Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, step.Operation, response.Status, response.Changed, response.Code));
            results.Add(new ControllerStepResult(step.Operation, response.Status, response.Code, response.Changed, response.Persistence, response.Inverse));
            if (response.Status != ControllerStatus.Succeeded)
            {
                failed = response;
                break;
            }
        }

        var after = Capture();
        var changed = results.Any(result => result.Changed);
        var persistence = results.Any(result => result.Persistence == ControllerPersistence.NotSaved) ? ControllerPersistence.NotSaved
            : results.Any(result => result.Persistence == ControllerPersistence.Saved) ? ControllerPersistence.Saved
            : ControllerPersistence.NotApplicable;
        return failed is null
            ? Respond(request, ControllerStatus.Succeeded, changed ? null : "no_change", null, before, after, null, changed, persistence) with { Steps = results }
            : Respond(request, failed.Status, failed.Code, failed.Message, before, after, null, changed, persistence) with { Steps = results };
    }

    /// <summary>The first difference between a batch's expectation and the state now; null when it holds.</summary>
    private static string? Mismatch(BatchExpectation expected, ControllerState now) =>
        expected.ActiveTool is { } tool && tool != now.ActiveTool ? "The active tool changed since." :
        expected.ToolOrder is { } order && !order.SequenceEqual(now.ToolOrder) ? "The tool order changed since." :
        expected.DockSide is { } side && side != now.DockSide ? "FloatingTools was docked elsewhere since." :
        expected.Appearance is { } mode && mode != now.Appearance ? "The appearance changed since." :
        expected.PanelSize is { } size && size != now.PanelSize ? "The panel size changed since." :
        expected.ZoomPercent is { } percent && percent != now.ZoomPercent ? "The zoom changed since." :
        null;

    private sealed record Run(ControllerResponse Response, string? Produced = null);

    /// <summary>What a step names, found in FloatingTools before anything runs: a note, and the conversation's messages.</summary>
    private sealed record Resolved(NoteHandoffTarget? Note, ControllerTranscript? Transcript = null);

    /// <summary>What an operation did beyond the state comparison: content it changed and text it produced.</summary>
    private sealed record Performed(OperationResult<bool> Result, bool ContentChanged = false, string? Produced = null, object? Data = null);

    private async Task<Run> RunAsync(ParsedControllerRequest request, IReadOnlyDictionary<int, Resolved> notes, IReadOnlyDictionary<int, string>? produced)
    {
        var before = Capture();
        if (request.Operation == ControllerOperations.Hello)
            return new(Respond(request, ControllerStatus.Succeeded, null, null, before, before, null) with
            {
                Before = null,
                Hello = new ControllerHello("FloatingTools", _appVersion, ControllerProtocol.SupportedVersions, ControllerOperations.All)
            });
        if (request.Operation == ControllerOperations.StateRead)
            return new(Respond(request, ControllerStatus.Succeeded, null, null, before, before, null) with { Before = null });
        if (request.Operation == ControllerOperations.CapabilitiesRead)
            return new(Respond(request, ControllerStatus.Succeeded, null, null, before, before, null) with { Before = null, Data = Serialize(Capabilities()) });

        if (Conflict(request.Arguments, before) is { } conflict)
            return new(Respond(request, ControllerStatus.Conflict, "state_changed", conflict, before, before, null));
        if (request.Arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder } item
            && request.Operation == ControllerOperations.HistoryRedo)
            return new(Respond(request, ControllerStatus.Denied, "redo_not_allowed",
                $"Redo in {item.Context} would delete again; redo it in FloatingTools itself.", before, before, null));
        if (request.Arguments is ShortcutArguments { ExpectedKeys: { } expectedKeys } shortcut
            && !string.Equals(Workspace?.ShortcutKeys(shortcut.Id), expectedKeys, StringComparison.Ordinal))
            return new(Respond(request, ControllerStatus.Conflict, "state_changed", "The shortcut changed since.", before, before, null));

        var previousKeys = request.Arguments is ShortcutArguments s ? Workspace?.ShortcutKeys(s.Id) : null;
        var previousCustomized = request.Arguments is ShortcutArguments s2 && Workspace?.Shortcuts().FirstOrDefault(x => x.Id == s2.Id) is { } info ? info : null;
        var performed = await PerformAsync(request, notes.TryGetValue(0, out var resolved) ? resolved : null, produced);
        var after = Capture();
        var changed = performed.ContentChanged && performed.Result.Succeeded || !SameState(before, after)
            || request.Arguments is ShortcutArguments s3 && !string.Equals(previousKeys, Workspace?.ShortcutKeys(s3.Id), StringComparison.Ordinal);
        var persistence = changed ? Persist(request.Operation, request.Arguments) : ControllerPersistence.NotApplicable;
        var data = performed.Data is null ? (JsonElement?)null : Serialize(performed.Data);
        if (!performed.Result.Succeeded)
        {
            var (status, code) = Map(performed.Result);
            return new(Respond(request, status, code, performed.Result.Message, before, after, null, changed, persistence));
        }

        if (ControllerOperations.IsRead(request.Operation))
            return new(Respond(request, ControllerStatus.Succeeded, null, null, before, after, null) with { Before = null, Data = data });
        var keysAfter = request.Arguments is ShortcutArguments s4 ? Workspace?.ShortcutKeys(s4.Id) : null;
        var inverse = changed ? Inverse(request, before, after, previousCustomized, keysAfter) : null;
        return new(Respond(request, ControllerStatus.Succeeded, changed ? null : "no_change", null, before, after, inverse, changed, persistence),
            performed.Produced);
    }

    private async Task<Performed> PerformAsync(ParsedControllerRequest request, Resolved? resolved, IReadOnlyDictionary<int, string>? produced)
    {
        var note = resolved?.Note;
        var transcript = resolved?.Transcript;
        var navigation = _operations.Navigation!;
        var window = _operations.Window!;
        var items = _operations.Items!;
        var workspace = Workspace;
        switch (request.Operation, request.Arguments)
        {
            case (ControllerOperations.Activate, ActivateArguments a):
                return new(Changed(await navigation.ActivateAsync(ToTool(a.Tool))));
            case (ControllerOperations.Next, _):
                return new(Changed(await navigation.NextAsync()));
            case (ControllerOperations.Previous, _):
                return new(Changed(await navigation.PreviousAsync()));
            case (ControllerOperations.ReturnToPrevious, _):
                return new(Changed(await navigation.ReturnToPreviousAsync()));
            case (ControllerOperations.PanelOpen, _):
                return new(await window.OpenPanelAsync());
            case (ControllerOperations.PanelClose, _):
                return new(await window.ClosePanelAsync());
            case (ControllerOperations.AppShow, _):
                return new(await window.SetApplicationVisibleAsync(true));
            case (ControllerOperations.AppHide, _):
                return new(await window.SetApplicationVisibleAsync(false));
            case (ControllerOperations.Dock, DockArguments a):
                return new(await window.DockAsync(ToDockSide(a.Side)));
            case (ControllerOperations.AppearanceSet, AppearanceArguments a):
                return new(_operations.Appearance!.Set(ToAppearance(a.Mode)));
            case (ControllerOperations.PanelSetSize, PanelSizeArguments a):
                return new(window.SetPanelSize(a.Size == ControllerPanelSize.Large ? PanelSizePreset.Large : PanelSizePreset.Standard));
            case (ControllerOperations.PanelZoom, ZoomArguments { Percent: { } percent }):
                return new(window.SetZoom(percent));
            case (ControllerOperations.PanelZoom, ZoomArguments { Change: { } change }):
                return new(window.Zoom(change switch
                {
                    ControllerZoomChange.In => PanelZoomChange.In,
                    ControllerZoomChange.Out => PanelZoomChange.Out,
                    _ => PanelZoomChange.Reset
                }));
            case (ControllerOperations.OrderMove, MoveToolArguments a):
                return new(Changed(navigation.Move(ToTool(a.Tool), a.Position)));
            case (ControllerOperations.OrderReset, _):
                return new(Changed(navigation.ResetOrder()));
            case (ControllerOperations.HistoryUndo, HistoryArguments a):
                return new(Changed(await items.UndoAsync(ToContext(a.Context))), ContentChanged: a.Context != ControllerHistoryContext.ToolOrder);
            case (ControllerOperations.HistoryRedo, HistoryArguments a):
                return new(Changed(await items.RedoAsync(ToContext(a.Context))));
        }

        if (workspace is null) return new(OperationResult<bool>.Failure(OperationStatus.Unavailable, "FloatingTools is still starting.", "starting"));
        switch (request.Operation, request.Arguments)
        {
            case (ControllerOperations.SettingsRead, SettingsReadArguments a):
                return new(OperationResult<bool>.Success(true), Data: a.Topic switch
                {
                    ControllerSettingsTopic.Languages => workspace.Languages(),
                    ControllerSettingsTopic.Shortcuts => workspace.Shortcuts(),
                    _ => (object)workspace.AiModels(),
                });
            case (ControllerOperations.PageOpen, PageArguments a):
                return new(await workspace.OpenPageAsync(a.Page));
            case (ControllerOperations.ShortcutSet, ShortcutArguments a):
                return new(workspace.SetShortcut(a.Id, a.Keys));
            case (ControllerOperations.NotesOpen, _) when note is not null:
                return new(await workspace.OpenNoteAsync(note.Id));
            case (ControllerOperations.NotesCreate, NoteCreateArguments a):
                return Content(await workspace.CreateNoteAsync(a.Text, CancellationToken.None));
            case (ControllerOperations.NotesAppend, NoteAppendArguments a) when note is not null:
            {
                var text = a.TextFromStep is { } from ? produced?.GetValueOrDefault(from) : a.Text;
                if (string.IsNullOrWhiteSpace(text))
                    return new(OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no text to add.", "no_text"));
                return Content(await workspace.AppendToNoteAsync(note.Id, text, CancellationToken.None));
            }
            case (ControllerOperations.NotesRead, _) when note is not null:
                return new(OperationResult<bool>.Success(true), Data: workspace.ReadNote(note.Id, MaximumReadCharacters));
            case (ControllerOperations.CalendarShowDate, DateArguments a):
                return new(await workspace.ShowCalendarDateAsync(ParseDate(a.Date)));
            case (ControllerOperations.CalendarAddEvent, CalendarEventArguments a):
                return Content(await workspace.AddCalendarEventAsync(ParseDate(a.Date), a.Text, CancellationToken.None));
            case (ControllerOperations.CalendarRead, CalendarRangeArguments a):
                return new(OperationResult<bool>.Success(true), Data: workspace.ReadCalendar(ParseDate(a.From), ParseDate(a.To), MaximumCalendarEvents));
            case (ControllerOperations.QuickChatNew, _):
                return Content(await workspace.NewChatAsync(CancellationToken.None));
            case (ControllerOperations.QuickChatDraft, TextArguments a):
                return Content(await workspace.DraftChatAsync(a.Text, CancellationToken.None));
            case (ControllerOperations.TranslationPrepare, TextArguments a):
                return Content(await workspace.PrepareTranslationAsync(a.Text, CancellationToken.None));
            case (ControllerOperations.TranslationTranslate, TranslateArguments a):
            {
                var translated = await workspace.TranslateAsync(a.Text, a.Language, CancellationToken.None);
                return translated.Succeeded
                    ? new(OperationResult<bool>.Success(true), ContentChanged: true, Produced: translated.Value)
                    : new(OperationResult<bool>.Failure(translated.Status, translated.Message ?? "The text was not translated.", translated.FailureCode));
            }
            case (ControllerOperations.TextCaptureStart, _):
                return Content(workspace.StartTextCapture());
            case (ControllerOperations.ConversationCopy, _) when transcript is not null:
                return Content(workspace.CopyTranscript(transcript));
            case (ControllerOperations.ConversationToNote, ConversationNoteArguments a) when transcript is not null:
                return Content(await workspace.TranscriptToNoteAsync(transcript, a.Note is null ? null : note?.Id, CancellationToken.None));
            default:
                return new(OperationResult<bool>.Failure(OperationStatus.InvalidInput, "Unsupported operation."));
        }
    }

    private static Performed Content<T>(OperationResult<T> result) =>
        result.Succeeded
            ? new(OperationResult<bool>.Success(true), ContentChanged: true)
            : new(OperationResult<bool>.Failure(result.Status, result.Message ?? "The operation failed.", result.FailureCode));

    private static DateOnly ParseDate(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private ControllerCapabilitiesData Capabilities() => new(
        ControllerPermissions.Categories.Select(category => new ControllerCategoryState(category, Permissions.PolicyFor(category),
            ControllerPermissions.NeedsInstruction(category))).ToArray(),
        ControllerOperations.All.Where(operation => operation != ControllerOperations.BatchRun)
            .Where(operation => Workspace is not null || !IsWorkspaceOperation(operation))
            .Select(operation => ControllerOperations.Category(operation) is { } category
                ? new ControllerCapability(operation, category, Permissions.PolicyFor(category))
                : new ControllerCapability(operation, null, ControllerPermissionPolicy.Allow)).ToArray());

    private static JsonElement Serialize(object data) => JsonSerializer.SerializeToElement(data, data.GetType(), ControllerProtocol.Json);

    /// <summary>The caller's expected current value, checked against the state read in this same step.</summary>
    private static string? Conflict(object arguments, ControllerState now) => arguments switch
    {
        ExpectedToolArguments { ExpectedTool: { } tool } when tool != now.ActiveTool => "The active tool changed since.",
        ActivateArguments { ExpectedTool: { } tool } when tool != now.ActiveTool => "The active tool changed since.",
        DockArguments { ExpectedSide: { } side } when side != now.DockSide => "FloatingTools was docked elsewhere since.",
        AppearanceArguments { ExpectedMode: { } mode } when mode != now.Appearance => "The appearance changed since.",
        PanelSizeArguments { ExpectedSize: { } size } when size != now.PanelSize => "The panel size changed since.",
        ZoomArguments { ExpectedPercent: { } percent } when percent != now.ZoomPercent => "The zoom changed since.",
        MoveToolArguments { ExpectedOrder: { } order } when !order.SequenceEqual(now.ToolOrder) => "The tool order changed since.",
        OrderArguments { ExpectedOrder: { } order } when !order.SequenceEqual(now.ToolOrder) => "The tool order changed since.",
        HistoryArguments { ExpectedOrder: { } order } when !order.SequenceEqual(now.ToolOrder) => "The tool order changed since.",
        HistoryArguments { ExpectedUndoCount: { } count } h
            when count != now.History.Single(entry => entry.Context == h.Context).Undo => "The tool order history changed since.",
        _ => null
    };

    private ControllerPersistence Persist(string operation, object arguments)
    {
        switch (operation)
        {
            case ControllerOperations.AppearanceSet:
                return ControllerPersistence.Saved; // saved before it was applied
            case ControllerOperations.AppShow or ControllerOperations.AppHide
                or ControllerOperations.PanelOpen or ControllerOperations.PanelClose
                or ControllerOperations.PageOpen or ControllerOperations.NotesOpen or ControllerOperations.CalendarShowDate
                or ControllerOperations.QuickChatDraft or ControllerOperations.TranslationPrepare or ControllerOperations.TextCaptureStart
                or ControllerOperations.ConversationCopy:
                return ControllerPersistence.NotApplicable; // where the panel is, drafts and composers are not kept
            case ControllerOperations.HistoryUndo or ControllerOperations.HistoryRedo
                when arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder }:
                return ControllerPersistence.Saved; // an item history step reports success only once saved
            case ControllerOperations.NotesCreate or ControllerOperations.NotesAppend or ControllerOperations.ConversationToNote or ControllerOperations.CalendarAddEvent
                or ControllerOperations.QuickChatNew or ControllerOperations.TranslationTranslate:
                return ControllerPersistence.Saved; // each tool reports success only once it saved
            default:
                return _operations.Window!.SaveSettingsNow() ? ControllerPersistence.Saved : ControllerPersistence.NotSaved;
        }
    }

    /// <summary>The request that puts a change back, guarded by the state this change left.</summary>
    private static ControllerInverse? Inverse(ParsedControllerRequest request, ControllerState before, ControllerState after,
        ControllerShortcutData? shortcutBefore, string? shortcutKeysAfter)
    {
        switch (request.Operation)
        {
            case ControllerOperations.Activate or ControllerOperations.Next or ControllerOperations.Previous
                or ControllerOperations.ReturnToPrevious or ControllerOperations.PageOpen:
                if (request.Operation == ControllerOperations.PageOpen && before.Panel == after.Panel && before.ActiveTool == after.ActiveTool
                    && before.PanelVisible == after.PanelVisible)
                    return null; // another page of the same tool: nothing to put back from here
                return before.Panel == ControllerPanel.ActiveTool && before.PanelVisible
                    ? Build(ControllerOperations.Activate, new ActivateArguments(before.ActiveTool, after.ActiveTool))
                    : Build(ControllerOperations.PanelClose, new ExpectedToolArguments(after.ActiveTool));
            case ControllerOperations.PanelOpen:
                return Build(ControllerOperations.PanelClose, new ExpectedToolArguments(after.ActiveTool));
            case ControllerOperations.PanelClose:
                return before.Panel == ControllerPanel.ActiveTool
                    ? Build(ControllerOperations.PanelOpen, new ExpectedToolArguments(after.ActiveTool))
                    : null;
            case ControllerOperations.AppShow:
                return Build(ControllerOperations.AppHide, new EmptyArguments());
            case ControllerOperations.AppHide:
                return Build(ControllerOperations.AppShow, new EmptyArguments());
            case ControllerOperations.Dock:
                return before.DockSide is { } side && after.DockSide is { } now
                    ? Build(ControllerOperations.Dock, new DockArguments(side, now))
                    : null;
            case ControllerOperations.AppearanceSet:
                return Build(ControllerOperations.AppearanceSet, new AppearanceArguments(before.Appearance, after.Appearance));
            case ControllerOperations.PanelSetSize:
                return Build(ControllerOperations.PanelSetSize, new PanelSizeArguments(before.PanelSize, after.PanelSize));
            case ControllerOperations.PanelZoom:
                return Build(ControllerOperations.PanelZoom, new ZoomArguments(null, before.ZoomPercent, after.ZoomPercent));
            case ControllerOperations.OrderMove or ControllerOperations.OrderReset:
                return Build(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.ToolOrder,
                    after.ToolOrder, UndoCount(after, ControllerHistoryContext.ToolOrder)));
            case ControllerOperations.HistoryUndo when request.Arguments is HistoryArguments { Context: ControllerHistoryContext.ToolOrder }:
                return Build(ControllerOperations.HistoryRedo, new HistoryArguments(ControllerHistoryContext.ToolOrder, after.ToolOrder, null));
            case ControllerOperations.HistoryRedo when request.Arguments is HistoryArguments { Context: ControllerHistoryContext.ToolOrder }:
                return Build(ControllerOperations.HistoryUndo, new HistoryArguments(ControllerHistoryContext.ToolOrder,
                    after.ToolOrder, UndoCount(after, ControllerHistoryContext.ToolOrder)));
            case ControllerOperations.ShortcutSet when request.Arguments is ShortcutArguments a && shortcutBefore is { } previous:
            {
                // Back to the keys it had: its default, turned off, or the one gesture it had (several
                // custom gestures cannot be set from here, so that change has no put-back).
                if (previous.Customized && !previous.Disabled && previous.Keys.Contains(" / ", StringComparison.Ordinal)) return null;
                string? keys = !previous.Customized ? null : previous.Disabled ? string.Empty : previous.Keys;
                return Build(ControllerOperations.ShortcutSet, new ShortcutArguments(a.Id, keys, shortcutKeysAfter ?? string.Empty));
            }
            default:
                // An item history Undo is put back with Redo in FloatingTools itself (a controller
                // redo would delete again, which is refused). Notes, events, drafts and translations
                // are taken back in their own tool (Ctrl+Z there), never deleted from here.
                return null;
        }
    }

    private static int UndoCount(ControllerState state, ControllerHistoryContext context) =>
        state.History.Single(entry => entry.Context == context).Undo;

    private static ControllerInverse Build(string operation, object arguments) =>
        new(operation, JsonSerializer.SerializeToElement(arguments, arguments.GetType(), ControllerProtocol.Json));

    /// <summary>Reads the whole controller-visible state. No tool content.</summary>
    public ControllerState Capture()
    {
        var navigation = _operations.Navigation!.ReadState();
        var window = _operations.Window!.Read();
        return new ControllerState(
            FromTool(navigation.ActiveTool),
            navigation.PreviouslyActiveTool is { } previous ? FromTool(previous) : null,
            navigation.Panel switch
            {
                PanelState.ToolMenu => ControllerPanel.ToolMenu,
                PanelState.ActiveTool => ControllerPanel.ActiveTool,
                PanelState.ApplicationSettings => ControllerPanel.ApplicationSettings,
                _ => ControllerPanel.Closed
            },
            window.IsPanelVisible,
            !window.IsApplicationHidden,
            window.Blocker switch
            {
                WindowBlockers.Stopping => ControllerBusy.Stopping,
                WindowBlockers.CaptureActive => ControllerBusy.CaptureActive,
                WindowBlockers.DragActive => ControllerBusy.DragActive,
                WindowBlockers.NotReady => ControllerBusy.NotReady,
                _ => null
            },
            navigation.Order.Select(FromTool).ToArray(),
            navigation.IsDefaultOrder,
            window.DockSide switch
            {
                DockSide.Left => ControllerDockSide.Left,
                DockSide.Top => ControllerDockSide.Top,
                DockSide.Right => ControllerDockSide.Right,
                _ => null
            },
            _operations.Appearance!.Mode switch
            {
                AppAppearanceMode.Dark => ControllerAppearance.Dark,
                AppAppearanceMode.Light => ControllerAppearance.Light,
                _ => ControllerAppearance.System
            },
            _operations.Appearance.AppliedTheme switch
            {
                AppTheme.Dark => ControllerTheme.Dark,
                AppTheme.Light => ControllerTheme.Light,
                _ => null
            },
            window.PanelSize == PanelSizePreset.Large ? ControllerPanelSize.Large : ControllerPanelSize.Standard,
            (int)Math.Round(window.ZoomPercentage),
            (int)Math.Round(window.ZoomMinimum),
            (int)Math.Round(window.ZoomMaximum),
            _applicationLanguage() switch
            {
                ApplicationLanguageMode.English => ControllerLanguage.English,
                ApplicationLanguageMode.Hebrew => ControllerLanguage.Hebrew,
                _ => ControllerLanguage.System
            },
            _operations.Items!.ReadHistory()
                .Select(entry => new ControllerHistoryCount(FromContext(entry.Context), entry.UndoCount, entry.RedoCount))
                .ToArray(),
            Workspace?.CurrentPage());
    }

    private static bool SameState(ControllerState a, ControllerState b) =>
        a with { ToolOrder = [], History = [] } == b with { ToolOrder = [], History = [] }
        && a.ToolOrder.SequenceEqual(b.ToolOrder)
        && a.History.SequenceEqual(b.History);

    private static OperationResult<bool> Changed<T>(OperationResult<T> result) =>
        result.Succeeded
            ? OperationResult<bool>.Success(true) // the state comparison decides whether anything changed
            : OperationResult<bool>.Failure(result.Status, result.Message ?? "The operation failed.", result.FailureCode);

    private static (ControllerStatus Status, string Code) Map(OperationResult<bool> result)
    {
        var code = (result.FailureCode ?? result.Status.ToString()).Replace('-', '_').ToLowerInvariant();
        var status = result.FailureCode switch
        {
            WindowBlockers.CaptureActive or WindowBlockers.DragActive => ControllerStatus.Busy,
            "conflict" => ControllerStatus.Conflict,
            _ => result.Status switch
            {
                OperationStatus.InvalidInput => ControllerStatus.InvalidInput,
                OperationStatus.NothingFound => ControllerStatus.NothingToDo,
                OperationStatus.Unavailable or OperationStatus.NotConfigured => ControllerStatus.Unavailable,
                _ => ControllerStatus.Failed
            }
        };
        return (status, result.Status == OperationStatus.NothingFound && result.FailureCode is null ? "nothing_to_do" : code);
    }

    private static ControllerResponse Respond(
        ParsedControllerRequest request,
        ControllerStatus status,
        string? code,
        string? message,
        ControllerState before,
        ControllerState after,
        ControllerInverse? inverse,
        bool changed = false,
        ControllerPersistence persistence = ControllerPersistence.NotApplicable) =>
        new(ControllerProtocol.Name, ControllerProtocol.Version, request.RequestId, status, code, message,
            changed, persistence, before, after, inverse, null);

    public static ToolId ToTool(ControllerTool tool) => tool switch
    {
        ControllerTool.Controller => ToolId.Controller,
        ControllerTool.Notes => ToolId.Notes,
        ControllerTool.QuickChat => ToolId.QuickChat,
        ControllerTool.Calendar => ToolId.Calendar,
        _ => ToolId.Translation
    };

    public static ControllerTool FromTool(ToolId tool) => tool switch
    {
        ToolId.Controller => ControllerTool.Controller,
        ToolId.Notes => ControllerTool.Notes,
        ToolId.QuickChat => ControllerTool.QuickChat,
        ToolId.Calendar => ControllerTool.Calendar,
        _ => ControllerTool.Translation
    };

    private static DockSide ToDockSide(ControllerDockSide side) => side switch
    {
        ControllerDockSide.Left => DockSide.Left,
        ControllerDockSide.Top => DockSide.Top,
        _ => DockSide.Right
    };

    private static AppAppearanceMode ToAppearance(ControllerAppearance mode) => mode switch
    {
        ControllerAppearance.Dark => AppAppearanceMode.Dark,
        ControllerAppearance.Light => AppAppearanceMode.Light,
        _ => AppAppearanceMode.System
    };

    private static HistoryContext ToContext(ControllerHistoryContext context) => context switch
    {
        ControllerHistoryContext.Notes => HistoryContext.Notes,
        ControllerHistoryContext.QuickChat => HistoryContext.QuickChat,
        ControllerHistoryContext.Translation => HistoryContext.Translation,
        ControllerHistoryContext.Calendar => HistoryContext.Calendar,
        _ => HistoryContext.ToolOrder
    };

    private static ControllerHistoryContext FromContext(HistoryContext context) => context switch
    {
        HistoryContext.Notes => ControllerHistoryContext.Notes,
        HistoryContext.QuickChat => ControllerHistoryContext.QuickChat,
        HistoryContext.Translation => ControllerHistoryContext.Translation,
        HistoryContext.Calendar => ControllerHistoryContext.Calendar,
        _ => ControllerHistoryContext.ToolOrder
    };
}
