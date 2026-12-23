using System.Globalization;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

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
/// deletion (an item history's redo deletes again); deleting, credentials and files; an Undo in a
/// content history without a receipt for a change the Controller itself made there.
///
/// Authorization holds for the whole run, not only at its start (Codex review H2): after waiting in
/// the queue the client is checked again; an approval counts only for the request, AI Menu process,
/// instruction and permissions it was asked for (checked before "Always allow" is saved); and right
/// before each step, control must still be on, the client still paired, the permissions unchanged
/// and, for instruction-bound steps, the same instruction still running. A change of any of them,
/// or the owner ending the instruction, cancels the step that is running (its operation gets the
/// token) and stops the steps after it. Steps already done stay done and are reported as done;
/// nothing is rolled back, retried or recalled.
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
    private readonly ControllerReceipts _receipts = new();
    private CancellationTokenSource? _running;
    private bool _watchingPermissions;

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

    /// <summary>
    /// Which client may be served: the AI Menu the owner paired. Null: no client check (tests and
    /// compositions without settings); FloatingTools itself always sets it.
    /// </summary>
    public IAiMenuClientTrust? ClientTrust { get; init; }

    /// <summary>Today in the owner's time zone (calendar dates are local days).</summary>
    public Func<DateOnly> Today { get; init; } = () => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>Raised (on the UI thread) after every request that reached an operation.</summary>
    public event Action<ControllerActivity>? Activity;

    public TimeSpan QueueTimeout { get; init; } = ControllerProtocol.QueueTimeout;

    /// <summary>
    /// Stops the request running now: its current step is cancelled and no further step runs. Called
    /// when the owner turns control off, forgets or replaces the pairing, or changes a permission.
    /// Steps already done stay done.
    /// </summary>
    public void CancelRunning() => _running?.Cancel();

    /// <summary>Runs a request from an unknown peer (no instruction-bound operation can run). Call on the UI thread.</summary>
    public Task<ControllerResponse> ExecuteAsync(ParsedControllerRequest request) => ExecuteAsync(request, ControllerPeer.Unknown);

    /// <summary>Runs a request from <paramref name="peer"/>, as Windows reported the pipe client. Call on the UI thread.</summary>
    public async Task<ControllerResponse> ExecuteAsync(ParsedControllerRequest request, ControllerPeer peer)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_watchingPermissions)
        {
            _watchingPermissions = true;
            Permissions.Changed += (_, _) => CancelRunning();
        }

        if (!_isEnabled())
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, "controller_disabled",
                "AI Menu control is turned off in FloatingTools Settings.");
        // Only the AI Menu the owner paired is served; any other client learns nothing more.
        if (ClientTrust?.CheckClient(peer) is { } untrusted)
        {
            Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, ControllerStatus.Denied, false, untrusted));
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, untrusted,
                untrusted == PairedAiMenuServer.NotPairedCode
                    ? "FloatingTools is not paired with this AI Menu. Pair it in FloatingTools Settings → AI Menu control."
                    : "FloatingTools serves only the AI Menu it is paired with.");
        }

        if (!await _gate.WaitAsync(QueueTimeout))
            return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Busy, "controller_busy",
                "FloatingTools is still finishing an earlier request.");
        try
        {
            // Turned off, or the pairing changed, while this request waited.
            if (!_isEnabled())
                return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, "controller_disabled",
                    "AI Menu control is turned off in FloatingTools Settings.");
            if (ClientTrust?.CheckClient(peer) is { } revoked)
            {
                Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, ControllerStatus.Denied, false, revoked));
                return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Denied, revoked,
                    "FloatingTools serves only the AI Menu it is paired with.");
            }
            if (_operations.Navigation is null || _operations.Window is null || _operations.Appearance is null || _operations.Items is null)
                return ControllerRequestParser.Error(request.RequestId, ControllerStatus.Unavailable, "starting", "FloatingTools is still starting.");

            var steps = request.Arguments is ParsedBatch parsedBatch ? parsedBatch.Steps : [request];
            var (refusal, authorization) = await AuthorizeAsync(request, steps, peer);
            if (refusal is not null || authorization is null)
            {
                refusal ??= Refuse(request, ControllerStatus.Denied, "authorization_changed", "The request was not authorized.");
                // Refused before anything ran: recorded too (operation and code only), for Settings.
                Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, refusal.Status, false, refusal.Code));
                return refusal;
            }

            // The run's token: cancelled when the owner's instruction ends (for instruction-bound
            // work) or by CancelRunning (control off, pairing or permission changed).
            using var running = authorization.NeedsInstruction
                ? CancellationTokenSource.CreateLinkedTokenSource(Instruction.Token)
                : new CancellationTokenSource();
            _running = running;
            try
            {
                if (request.Arguments is ParsedBatch batch) return await RunBatchAsync(request, batch, authorization, peer, running.Token);
                var response = Revalidate(request, peer, authorization, running.Token) is { } stopped
                    ? new Run(stopped)
                    : await RunAsync(request, peer, authorization, 0, null, running.Token);
                Activity?.Invoke(new ControllerActivity(DateTimeOffset.Now, request.Operation, response.Response.Status, response.Response.Changed, response.Response.Code));
                return response.Response;
            }
            finally
            {
                _running = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// What a request was authorized with: what each step resolved to, the instruction and the
    /// permissions as they were once the owner answered, and the AI Menu program asking.
    /// </summary>
    private sealed record Authorization(
        IReadOnlyDictionary<int, Resolved> Steps,
        long InstructionGeneration,
        long PermissionsRevision,
        bool NeedsInstruction,
        string? ClientPath);

    /// <summary>
    /// Right before a step runs: control still on, the client still paired, the permissions as they
    /// were authorized, and for an instruction-bound step the same instruction still running. Null
    /// when the step may run.
    /// </summary>
    private ControllerResponse? Revalidate(ParsedControllerRequest step, ControllerPeer peer, Authorization authorization, CancellationToken token)
    {
        if (!_isEnabled() || ClientTrust?.CheckClient(peer) is not null || Permissions.Revision != authorization.PermissionsRevision)
            return Stopped(step, "authorization_changed",
                "Not done: AI Menu control was turned off, the pairing or a permission changed. Steps already done stay done.");
        var category = ControllerOperations.Category(step.Operation, step.Arguments);
        if (token.IsCancellationRequested
            || category is { } c && ControllerPermissions.NeedsInstruction(c)
               && (!Instruction.Covers(peer) || Instruction.Generation != authorization.InstructionGeneration))
            return Stopped(step, "instruction_ended", "Not done: the owner's instruction ended. Steps already done stay done.");
        return null;
    }

    private ControllerResponse Stopped(ParsedControllerRequest step, string code, string message)
    {
        var now = Capture();
        return Respond(step, ControllerStatus.Denied, code, message, now, now, null);
    }

    // ------------------------------------------------------------------ authorization

    /// <summary>
    /// Decides the whole request before any of it runs: categories, instruction binding, the
    /// notes it names (found in FloatingTools, so a title never leaves it), the receipt an Undo
    /// names, the provider and model a translation will use, then one approval for everything set
    /// to Ask. Returns a refusal, or what was authorized.
    /// </summary>
    private async Task<(ControllerResponse? Refusal, Authorization? Authorization)> AuthorizeAsync(
        ParsedControllerRequest request, IReadOnlyList<ParsedControllerRequest> steps, ControllerPeer peer)
    {
        var notes = new Dictionary<int, Resolved>();
        var asks = new List<ControllerApprovalItem>();
        var clientPath = Instruction.Covers(peer) ? peer.ImagePath ?? Instruction.ServerPath : null;
        var needsInstruction = false;
        var instructionGeneration = Instruction.Generation;
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (ControllerOperations.Category(step.Operation, step.Arguments) is not { } category) continue;
            // Content histories: never Redo (it deletes again), and Undo only with the receipt of a
            // change the Controller made there, so the owner's own changes are never undone from here.
            if (step.Arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder } history)
            {
                if (step.Operation == ControllerOperations.HistoryRedo)
                    return (Refuse(request, ControllerStatus.Denied, "redo_not_allowed",
                        $"Redo in {history.Context} would delete again; redo it in FloatingTools itself."), null);
                if (history.Receipt is null)
                    return (Refuse(request, ControllerStatus.Denied, "receipt_required",
                        "Only a change the Controller made can be undone from here, with the receipt FloatingTools returned for it. Undo other changes in FloatingTools itself (Ctrl+Z)."), null);
            }

            var policy = Permissions.PolicyFor(category);
            if (policy == ControllerPermissionPolicy.Unavailable)
                return (Refuse(request, ControllerStatus.Denied, "stage_gated", "That kind of operation is not available from the Controller yet."), null);
            if (policy == ControllerPermissionPolicy.Deny)
            {
                // The owner's own instruction met their own Deny: the Controller tool points to the setting.
                if (Instruction.Covers(peer)) Instruction.CountPermissionDenial();
                return (Refuse(request, ControllerStatus.Denied, "permission_denied", "The owner does not allow that kind of operation."), null);
            }
            if (ControllerPermissions.NeedsInstruction(category))
            {
                if (!Instruction.Covers(peer))
                    return (Refuse(request, ControllerStatus.Denied, "instruction_required",
                        "This runs only while the owner's own instruction from FloatingTools' Controller is being carried out."), null);
                needsInstruction = true;
            }

            if (Workspace is null && IsWorkspaceOperation(step.Operation))
                return (Refuse(request, ControllerStatus.Unavailable, "starting", "FloatingTools is still starting."), null);

            // The receipt of the Controller's own change: issued to this AI Menu program, for this
            // history, and that change still the latest there (nothing done since, by anyone).
            ControllerReceipt? receipt = null;
            if (step.Arguments is HistoryArguments { Context: not ControllerHistoryContext.ToolOrder, Receipt: { } receiptId } undo)
            {
                receipt = _receipts.Find(receiptId, ToContext(undo.Context), clientPath);
                if (receipt is null || !ReferenceEquals(_operations.Items!.LatestUndo(receipt.Context), receipt.Action))
                {
                    if (receipt is not null) _receipts.Remove(receipt.Id);
                    return (Refuse(request, ControllerStatus.Conflict, "receipt_stale",
                        "That change is no longer the latest one in its history (or the receipt is not known). Nothing was changed."), null);
                }
            }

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
                // Each lookup by name tells AI Menu whether such a note exists: a few per instruction
                // only, and a title that is not found, or found more than once, gets one answer that
                // does not say which (the owner is told the reason here, in the Controller tool).
                if (named == ControllerNoteTarget.Title && !Instruction.TryCountNoteLookup())
                    return (Refuse(request, ControllerStatus.Denied, "lookup_limit",
                        $"This instruction already looked up {ControllerInstructionScope.MaximumNoteLookups} notes by name."), null);
                var found = Workspace!.FindNote(named, title);
                if (!found.Succeeded || found.Value is null)
                {
                    if (found.FailureCode is "note_not_found" or "ambiguous_note")
                    {
                        Approvals.Notify(
                            found.FailureCode == "note_not_found"
                                ? $"No note is named “{title}”, so AI Menu's step was not done."
                                : $"Several notes match “{title}”, so AI Menu's step was not done. Open the one you mean in Notes.",
                            found.FailureCode == "note_not_found"
                                ? $"אין פתק בשם „{title}”, ולכן השלב של AI Menu לא בוצע."
                                : $"כמה פתקים מתאימים ל„{title}”, ולכן השלב של AI Menu לא בוצע. אפשר לפתוח את הפתק הרצוי בפתקים.");
                        return (Refuse(request, ControllerStatus.NothingToDo, "note_not_resolved",
                            "FloatingTools did not find exactly one note by that name. The owner was told in FloatingTools."), null);
                    }

                    var (status, code) = Map(OperationResult<bool>.Failure(found.Status, found.Message ?? "No such note.", found.FailureCode));
                    return (Refuse(request, status, code, found.Message ?? "No such note."), null);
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
                    }, "There are no such messages in the Controller conversation."), null);
                if (step.Arguments is ConversationNoteArguments && transcript.Markdown.Length > ApplicationToolHandoff.MaximumHandoffLength)
                    return (Refuse(request, ControllerStatus.InvalidInput, "too_long", "The conversation is too long for one note."), null);
            }

            // Where a translation will go, taken now: the owner approves that provider and model,
            // and nothing is sent if the route is different when the step runs.
            var route = step.Operation == ControllerOperations.TranslationTranslate ? TranslationRoute() : null;

            if (note is not null || transcript is not null || route is not null || receipt is not null)
                notes[index] = new Resolved(note, transcript, route, receipt);

            if (policy == ControllerPermissionPolicy.Ask || !Permissions.AllowsWithoutAsking(category, clientPath))
                asks.Add(Describe(step, category, index, notes));
        }

        if (asks.Count == 0)
            return (null, new Authorization(notes, instructionGeneration, Permissions.Revision, needsInstruction, clientPath));
        var binding = new ControllerApprovalBinding(request.RequestId, peer.ProcessId, peer.ImagePath, instructionGeneration, Permissions.Revision);
        var approval = new ControllerApprovalRequest(asks, asks.All(item => Permissions.CanAlwaysAllow(item.Category)), clientPath) { Binding = binding };
        var (answer, timedOut) = await Approvals.AskAsync(approval);
        switch (answer)
        {
            case null:
                return (Refuse(request, ControllerStatus.Unavailable, "approval_unavailable", "FloatingTools' Controller tool could not ask the owner."), null);
            case ControllerApprovalAnswer.Deny:
                return (Refuse(request, ControllerStatus.Denied, timedOut ? "approval_timeout" : "approval_declined",
                    timedOut ? "The owner did not answer in time." : "The owner declined."), null);
        }

        // The answer counts only for what it was asked for. Checked before "Always allow" is saved,
        // so an answer that arrives after the instruction ended (or anything else changed) grants nothing.
        if (needsInstruction && (!Instruction.Covers(peer) || Instruction.Generation != binding.InstructionGeneration))
            return (Refuse(request, ControllerStatus.Denied, "instruction_required", "The instruction ended before the approval."), null);
        if (!_isEnabled() || ClientTrust?.CheckClient(peer) is not null || Permissions.Revision != binding.PermissionsRevision)
            return (Refuse(request, ControllerStatus.Denied, "approval_stale",
                "AI Menu control, the pairing or a permission changed while the owner was asked. Nothing was done."), null);
        if (answer == ControllerApprovalAnswer.AlwaysAllow) Permissions.AlwaysAllow(asks.Select(item => item.Category), clientPath);
        return (null, new Authorization(notes, binding.InstructionGeneration, Permissions.Revision, needsInstruction, clientPath));
    }

    private ControllerRouteBinding? TranslationRoute() =>
        Workspace?.AiModels().Routes.FirstOrDefault(route => route.Purpose == "translation") is { } route ? new(route.Provider, route.Model) : null;

    private static bool IsWorkspaceOperation(string operation) => operation is ControllerOperations.SettingsRead or ControllerOperations.PageOpen
        or ControllerOperations.ShortcutSet or ControllerOperations.NotesOpen or ControllerOperations.NotesCreate or ControllerOperations.NotesAppend
        or ControllerOperations.NotesRead or ControllerOperations.CalendarShowDate or ControllerOperations.CalendarAddEvent
        or ControllerOperations.CalendarRead or ControllerOperations.QuickChatNew or ControllerOperations.QuickChatDraft
        or ControllerOperations.TranslationPrepare or ControllerOperations.TranslationTranslate or ControllerOperations.TextCaptureStart
        or ControllerOperations.ConversationCopy or ControllerOperations.ConversationToNote or ControllerOperations.QuickChatFloatComposer;

    /// <summary>What the owner is asked to approve, in FloatingTools' own words (the text shown is the text that will be used).</summary>
    private ControllerApprovalItem Describe(ParsedControllerRequest step, ControllerPermissionCategory category, int index, IReadOnlyDictionary<int, Resolved> notes)
    {
        string Title() => notes.TryGetValue(index, out var resolved) && resolved.Note is { } note ? note.Title : string.Empty;
        var transcript = notes.TryGetValue(index, out var found) ? found.Transcript : null;
        var count = transcript?.Messages ?? 0;
        var preview = transcript is null ? null : transcript.PlainText;
        // The provider and model the step is bound to (resolved once, in AuthorizeAsync).
        var provider = found?.Route?.ToString();
        var receipt = found?.Receipt;
        var (english, hebrew, detail) = (step.Operation, step.Arguments) switch
        {
            (ControllerOperations.HistoryUndo, _) when receipt is not null => (receipt.English, receipt.Hebrew, receipt.Detail),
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
            (ControllerOperations.QuickChatFloatComposer, _) => ("Open Quick Chat's floating composer", "פתיחת תיבת הכתיבה הצפה של הצ'אט המהיר", null),
            (ControllerOperations.AppearanceSetStyle, AppearanceStyleArguments a) => (
                $"Change the colour style to {SettingsStrings.English.StyleName(FromStyle(a.Style))}",
                $"שינוי סגנון הצבעים ל„{SettingsStrings.Hebrew.StyleName(FromStyle(a.Style))}”", null),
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
        // Whatever goes to an AI provider is shown in full (at most MaximumTextLength characters), so
        // the owner sees all of it before approving. Local copies may be shortened to a preview; the
        // card then says how long the whole is.
        var length = detail?.Length ?? 0;
        if (category != ControllerPermissionCategory.ExternalSend && detail is { Length: > PreviewLength })
            detail = detail[..(char.IsHighSurrogate(detail[PreviewLength - 1]) ? PreviewLength - 1 : PreviewLength)];
        return new ControllerApprovalItem(category, step.Operation, english, hebrew, detail, length);
    }

    /// <summary>How much of a local copy an approval shows (anything sent to a provider is shown in full).</summary>
    public const int PreviewLength = 280;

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
    private async Task<ControllerResponse> RunBatchAsync(ParsedControllerRequest request, ParsedBatch batch, Authorization authorization,
        ControllerPeer peer, CancellationToken token)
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
            // Authorized at the start, and still authorized now: otherwise this step and the rest are not run.
            var run = Revalidate(step, peer, authorization, token) is { } stopped
                ? new Run(stopped)
                : await RunAsync(step, peer, authorization, index, produced, token);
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

    /// <summary>
    /// What a step names, found in FloatingTools before anything runs: a note, the conversation's
    /// messages, the provider and model a translation will use, the receipt an Undo names.
    /// </summary>
    private sealed record Resolved(NoteHandoffTarget? Note, ControllerTranscript? Transcript = null,
        ControllerRouteBinding? Route = null, ControllerReceipt? Receipt = null);

    /// <summary>
    /// What an operation did beyond the state comparison: content it changed, text it produced, and
    /// the exact history step its command recorded (the only step a receipt is ever issued for).
    /// <paramref name="Committed"/>: something was saved, whatever <paramref name="Result"/> says.
    /// </summary>
    private sealed record Performed(OperationResult<bool> Result, bool ContentChanged = false, string? Produced = null, object? Data = null,
        IReversibleAction? Recorded = null, bool Committed = false);

    private async Task<Run> RunAsync(ParsedControllerRequest request, ControllerPeer peer, Authorization authorization, int index,
        IReadOnlyDictionary<int, string>? produced, CancellationToken token)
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
            && (request.Operation == ControllerOperations.HistoryRedo || item.Receipt is null))
            return new(Respond(request, ControllerStatus.Denied, request.Operation == ControllerOperations.HistoryRedo ? "redo_not_allowed" : "receipt_required",
                $"Only the Controller's own change in {item.Context} can be undone from here, with its receipt.", before, before, null));
        if (request.Arguments is ShortcutArguments { ExpectedKeys: { } expectedKeys } shortcut
            && !string.Equals(Workspace?.ShortcutKeys(shortcut.Id), expectedKeys, StringComparison.Ordinal))
            return new(Respond(request, ControllerStatus.Conflict, "state_changed", "The shortcut changed since.", before, before, null));

        var previousKeys = request.Arguments is ShortcutArguments s ? Workspace?.ShortcutKeys(s.Id) : null;
        var previousCustomized = request.Arguments is ShortcutArguments s2 && Workspace?.Shortcuts().FirstOrDefault(x => x.Id == s2.Id) is { } info ? info : null;
        var resolved = authorization.Steps.TryGetValue(index, out var found) ? found : null;
        // The step's authority (Codex closure review H2): the run's cancellation, plus this same
        // Revalidate asked again by the workspace right before each side effect, after every wait.
        using var authority = new ControllerStepAuthority(token, () => Revalidate(request, peer, authorization, token) is null);
        Performed performed;
        try
        {
            performed = await PerformAsync(request, resolved, produced, authority);
        }
        catch (OperationCanceledException) when (authority.Token.IsCancellationRequested)
        {
            performed = new(Cancelled(request.Operation));
        }

        // A request the instruction's end or a revocation cancelled reports that, whatever the tool said
        // (unless the tool had already saved something: then what it saved is reported).
        if (authority.Token.IsCancellationRequested && !performed.Committed && performed.Result.Succeeded is false && performed.Result.FailureCode != "cancelled")
            performed = performed with { Result = Cancelled(request.Operation) };
        var after = Capture();
        var changed = performed.ContentChanged && performed.Result.Succeeded || performed.Committed || !SameState(before, after)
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
        // Only for the exact step this operation's command recorded (Codex closure review H3).
        var receipt = performed.Recorded is { } recorded ? IssueReceipt(request, recorded, authorization.ClientPath) : null;
        var inverse = receipt is not null
            ? Build(ControllerOperations.HistoryUndo, new HistoryArguments(FromContext(receipt.Context), null, null, receipt.Id))
            : changed ? Inverse(request, before, after, previousCustomized, keysAfter) : null;
        return new(Respond(request, ControllerStatus.Succeeded, changed ? null : "no_change", null, before, after, inverse, changed, persistence),
            performed.Produced);
    }

    private static OperationResult<bool> Cancelled(string operation) => OperationResult<bool>.Failure(OperationStatus.Cancelled,
        operation == ControllerOperations.TranslationTranslate
            ? "Stopped while it ran. The text may already have reached the provider; stopping does not recall it."
            : "Stopped while it ran. It may have partly happened; nothing was rolled back.",
        "cancelled");

    /// <summary>
    /// A receipt for exactly <paramref name="recorded"/>, the step the operation's own command
    /// recorded. Never inferred from the history afterwards: an owner's change made while the
    /// operation waited is never the Controller's to undo. If the owner changed that history since,
    /// the receipt is already stale (receipt_stale when used), as for any later change.
    /// </summary>
    private ControllerReceipt IssueReceipt(ParsedControllerRequest request, IReversibleAction recorded, string? clientPath)
    {
        var (english, hebrew, detail) = request.Arguments switch
        {
            CalendarEventArguments a => ($"Undo: remove the event AI Menu added on {a.Date}", $"ביטול: הסרת האירוע ש-AI Menu הוסיף ב-{a.Date}", a.Text),
            _ => ($"Undo AI Menu's change: {recorded.Description}", $"ביטול השינוי של AI Menu: {recorded.Description}", (string?)null),
        };
        return _receipts.Issue(recorded.Context, recorded, clientPath, english, hebrew, detail);
    }

    private async Task<Performed> PerformAsync(ParsedControllerRequest request, Resolved? resolved, IReadOnlyDictionary<int, string>? produced,
        ControllerStepAuthority authority)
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
            case (ControllerOperations.AppearanceSetStyle, AppearanceStyleArguments a):
                return new(_operations.Appearance!.SetStyle(FromStyle(a.Style)));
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
            case (ControllerOperations.HistoryUndo, HistoryArguments { Context: ControllerHistoryContext.ToolOrder } a):
                return new(Changed(await items.UndoAsync(ToContext(a.Context))));
            case (ControllerOperations.HistoryUndo, HistoryArguments a) when resolved?.Receipt is { } receipt:
            {
                // Exactly the receipt's change, only while it is still the latest in its history.
                var undone = await items.UndoExactAsync(receipt.Context, receipt.Action, authority);
                if (undone.Succeeded || undone.FailureCode == "conflict") _receipts.Remove(receipt.Id);
                return new(Changed(undone), ContentChanged: undone.Succeeded);
            }
            case (ControllerOperations.HistoryUndo, _):
                return new(OperationResult<bool>.Failure(OperationStatus.InvalidInput, "Only the Controller's own change can be undone from here.", "receipt_required"));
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
                return new(await workspace.OpenPageAsync(a.Page, authority));
            case (ControllerOperations.ShortcutSet, ShortcutArguments a):
                return new(workspace.SetShortcut(a.Id, a.Keys));
            case (ControllerOperations.NotesOpen, _) when note is not null:
                return new(await workspace.OpenNoteAsync(note.Id, authority));
            case (ControllerOperations.NotesCreate, NoteCreateArguments a):
                return Content(await workspace.CreateNoteAsync(a.Text, authority));
            case (ControllerOperations.NotesAppend, NoteAppendArguments a) when note is not null:
            {
                var text = a.TextFromStep is { } from ? produced?.GetValueOrDefault(from) : a.Text;
                if (string.IsNullOrWhiteSpace(text))
                    return new(OperationResult<bool>.Failure(OperationStatus.InvalidInput, "There is no text to add.", "no_text"));
                return Content(await workspace.AppendToNoteAsync(note.Id, text, authority));
            }
            case (ControllerOperations.NotesRead, _) when note is not null:
                return new(OperationResult<bool>.Success(true), Data: workspace.ReadNote(note.Id, MaximumReadCharacters));
            case (ControllerOperations.CalendarShowDate, DateArguments a):
                return new(await workspace.ShowCalendarDateAsync(ParseDate(a.Date), authority));
            case (ControllerOperations.CalendarAddEvent, CalendarEventArguments a):
            {
                var added = await workspace.AddCalendarEventAsync(ParseDate(a.Date), a.Text, authority);
                return Content(added) with { Recorded = added.Succeeded ? added.Value?.Recorded : null };
            }
            case (ControllerOperations.CalendarRead, CalendarRangeArguments a):
                return new(OperationResult<bool>.Success(true), Data: workspace.ReadCalendar(ParseDate(a.From), ParseDate(a.To), MaximumCalendarEvents));
            case (ControllerOperations.QuickChatNew, _):
                return Content(await workspace.NewChatAsync(authority));
            case (ControllerOperations.QuickChatFloatComposer, _):
                return new(await workspace.FloatComposerAsync(authority));
            case (ControllerOperations.QuickChatDraft, TextArguments a):
                return Content(await workspace.DraftChatAsync(a.Text, authority));
            case (ControllerOperations.TranslationPrepare, TextArguments a):
                return Content(await workspace.PrepareTranslationAsync(a.Text, authority));
            case (ControllerOperations.TranslationTranslate, TranslateArguments a):
            {
                // Only to the provider and model the owner approved (approval_stale otherwise).
                var translated = await workspace.TranslateAsync(a.Text, a.Language, resolved?.Route, authority);
                if (!translated.Succeeded || translated.Value is not { } saved)
                    return new(OperationResult<bool>.Failure(translated.Status, translated.Message ?? "The text was not translated.", translated.FailureCode));
                // Saved in the history: reported as such, also when the step was revoked since. Its text
                // is handed to a later step only while this one may still act.
                return saved.Text is { } text
                    ? new(OperationResult<bool>.Success(true), ContentChanged: true, Produced: authority.MayStillAct ? text : null, Committed: true)
                    : new(OperationResult<bool>.Failure(OperationStatus.Failed, "The text has several meanings, so it was saved without a translation.", "not_translated"), Committed: true);
            }
            case (ControllerOperations.TextCaptureStart, _):
                return Content(workspace.StartTextCapture());
            case (ControllerOperations.ConversationCopy, _) when transcript is not null:
                return Content(workspace.CopyTranscript(transcript));
            case (ControllerOperations.ConversationToNote, ConversationNoteArguments a) when transcript is not null:
                return Content(await workspace.TranscriptToNoteAsync(transcript, a.Note is null ? null : note?.Id, authority));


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
                : new ControllerCapability(operation, null, ControllerPermissionPolicy.Allow)).ToArray(),
        Enum.GetValues<ControllerAppearanceStyle>());

    private static JsonElement Serialize(object data) => JsonSerializer.SerializeToElement(data, data.GetType(), ControllerProtocol.Json);

    /// <summary>The caller's expected current value, checked against the state read in this same step.</summary>
    private static string? Conflict(object arguments, ControllerState now) => arguments switch
    {
        ExpectedToolArguments { ExpectedTool: { } tool } when tool != now.ActiveTool => "The active tool changed since.",
        ActivateArguments { ExpectedTool: { } tool } when tool != now.ActiveTool => "The active tool changed since.",
        DockArguments { ExpectedSide: { } side } when side != now.DockSide => "FloatingTools was docked elsewhere since.",
        AppearanceArguments { ExpectedMode: { } mode } when mode != now.Appearance => "The appearance changed since.",
        AppearanceStyleArguments { ExpectedStyle: { } style } when style != now.AppearanceStyle => "The colour style changed since.",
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
            case ControllerOperations.AppearanceSet or ControllerOperations.AppearanceSetStyle:
                return ControllerPersistence.Saved; // saved before it was applied
            case ControllerOperations.AppShow or ControllerOperations.AppHide
                or ControllerOperations.PanelOpen or ControllerOperations.PanelClose
                or ControllerOperations.PageOpen or ControllerOperations.NotesOpen or ControllerOperations.CalendarShowDate
                or ControllerOperations.QuickChatDraft or ControllerOperations.TranslationPrepare or ControllerOperations.TextCaptureStart
                or ControllerOperations.ConversationCopy or ControllerOperations.QuickChatFloatComposer:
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
            case ControllerOperations.AppearanceSetStyle:
                return Build(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(before.AppearanceStyle, after.AppearanceStyle));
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
            _operations.Appearance.Style switch
            {
                AppAppearanceStyle.Paper => ControllerAppearanceStyle.Paper,
                AppAppearanceStyle.Ink => ControllerAppearanceStyle.Ink,
                AppAppearanceStyle.Mono => ControllerAppearanceStyle.Mono,
                AppAppearanceStyle.GraphiteTint => ControllerAppearanceStyle.GraphiteTint,
                _ => ControllerAppearanceStyle.Slate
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
            Workspace?.CurrentPage(),
            Workspace?.IsComposerFloating() == true);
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

    private static AppAppearanceStyle FromStyle(ControllerAppearanceStyle style) => style switch
    {
        ControllerAppearanceStyle.Paper => AppAppearanceStyle.Paper,
        ControllerAppearanceStyle.Ink => AppAppearanceStyle.Ink,
        ControllerAppearanceStyle.Mono => AppAppearanceStyle.Mono,
        ControllerAppearanceStyle.GraphiteTint => AppAppearanceStyle.GraphiteTint,
        _ => AppAppearanceStyle.Slate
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
