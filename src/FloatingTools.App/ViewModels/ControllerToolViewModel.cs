using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.ViewModels;

/// <summary>Whether the Controller tool can send instructions now, and if not, why.</summary>
public enum ControllerAvailability
{
    /// <summary>Not checked yet (nothing is contacted until the tool is first shown).</summary>
    Unknown,
    Ready,

    /// <summary>AI Menu's endpoint does not exist: AI Menu is not running (or is another user's).</summary>
    AiMenuNotRunning,

    /// <summary>AI Menu answered but is starting or stopping.</summary>
    AiMenuNotReady,

    /// <summary>FloatingTools' own AI Menu control is off, so AI Menu could not change anything.</summary>
    ControlOff,

    /// <summary>The installed AI Menu speaks another protocol version.</summary>
    VersionMismatch,

    /// <summary>AI Menu is running but has not allowed this FloatingTools (allowed only in AI Menu's own Settings).</summary>
    NotAllowedByAiMenu,

    /// <summary>A program other than the paired AI Menu answered on AI Menu's pipe; nothing was sent to it.</summary>
    UntrustedServer,

    /// <summary>No AI Menu is paired yet; the program that answered is offered for pairing in Settings. Nothing was sent.</summary>
    NotPaired,
}

public enum ControllerEntryKind { Instruction, Answer, Receipt, Question, Notice, Problem, Approval }

/// <summary>
/// One line of the Controller conversation. AI Menu's answers are Markdown, shown formatted by the
/// shared chat renderer (nothing in them runs); every other line is plain text.
/// </summary>
public sealed partial class ControllerEntry : ObservableObject
{
    public ControllerEntry(ControllerEntryKind kind, string text, IReadOnlyList<string>? options = null, string? undoId = null, AssistantOutcome? outcome = null)
    {
        Kind = kind;
        Text = text;
        Options = options ?? [];
        _undoId = undoId;
        Outcome = outcome;
        // The chat rule: a Hebrew receipt often opens with the app's Latin name ("FloatingTools מעוגן לשמאל").
        TextFlowDirection = MixedTextDirectionResolver.ResolveFirstParagraph(text).ToFlowDirection();
    }

    public ControllerEntryKind Kind { get; }
    public string Text { get; }
    public IReadOnlyList<string> Options { get; }
    public AssistantOutcome? Outcome { get; }
    public FlowDirection TextFlowDirection { get; }

    public bool IsInstruction => Kind == ControllerEntryKind.Instruction;
    public bool IsAnswer => Kind == ControllerEntryKind.Answer;

    /// <summary>"Add to Notes" for this message (null: not offered here).</summary>
    public INotesDestinationSource? NotesDestination { get; set; }
    public bool IsProblem => Kind == ControllerEntryKind.Problem;
    public bool IsApproval => Kind == ControllerEntryKind.Approval;

    /// <summary>The approval this entry asks for (null for every other kind).</summary>
    public ControllerApprovalRequest? Approval { get; init; }

    /// <summary>When the approval was shown (an answer needs the owner's own input after a short moment).</summary>
    public DateTimeOffset ShownAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>Whether the approval still waits for the owner.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsApprovalPending))]
    private bool _isAnswered;

    public bool IsApprovalPending => IsApproval && !IsAnswered;

    /// <summary>What happened to the approval, in the owner's language (shown once answered or expired).</summary>
    [ObservableProperty]
    private string? _approvalOutcome;

    /// <summary>Selected for copying (the conversation's selection, in order of the conversation).</summary>
    [ObservableProperty]
    private bool _isSelected;
    public bool HasOptions => Options.Count > 0;

    /// <summary>The receipt's Undo handle while something under it can still be put back.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    private string? _undoId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    private bool _isUndoing;

    /// <summary>A question's choices can be used once; after a choice (or a new instruction) they are spent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLiveOptions))]
    private bool _optionsSpent;

    /// <summary>Choices are shown only while they can still be used.</summary>
    public bool HasLiveOptions => HasOptions && !OptionsSpent;

    public bool CanUndo => UndoId is not null && !IsUndoing;
}

/// <summary>
/// FloatingTools' Controller tool: a compact place to tell AI Menu what to change in FloatingTools.
/// It is a client of AI Menu's assistant (one assistant, one provider configuration, AI Menu's
/// validation, receipts and Undo); FloatingTools holds no model, key or plan of its own.
///
/// The view model is owned by the app, so the draft, the conversation and an instruction still
/// running survive tool switches; an instruction that opens another tool still lands its receipt
/// here. Nothing is contacted until the tool is first shown, only the owner's "Open AI Menu" click
/// starts AI Menu, and every call is asynchronous (AI Menu calls back into FloatingTools on the UI thread while it works).
/// </summary>
public sealed partial class ControllerToolViewModel : ObservableObject
{
    private readonly IAiMenuAssistant _assistant;
    private readonly Func<bool> _controlEnabled;
    private readonly Action? _turnOnControl;
    private string? _runningRequestId;
    private bool _checking;

    public ControllerToolViewModel(IAiMenuAssistant assistant, Func<bool> controlEnabled, Action? turnOnControl = null)
    {
        _assistant = assistant ?? throw new ArgumentNullException(nameof(assistant));
        _controlEnabled = controlEnabled ?? throw new ArgumentNullException(nameof(controlEnabled));
        _turnOnControl = turnOnControl;
    }

    public ObservableCollection<ControllerEntry> Entries { get; } = [];

    /// <summary>The owner's running instruction (begun while an instruction from here is carried out).</summary>
    public ControllerInstructionScope? Instruction { get; init; }

    /// <summary>Approvals FloatingTools asks for while an instruction runs; shown in this conversation.</summary>
    public ControllerApprovals? Approvals
    {
        get => _approvals;
        init
        {
            _approvals = value;
            if (value is null) return;
            value.Requested += ShowApproval;
            value.Noticed += (english, hebrew) => Add(new ControllerEntry(ControllerEntryKind.Notice, Hebrew ? hebrew : english));
        }
    }

    private readonly ControllerApprovals? _approvals;

    /// <summary>Where Copy puts text (the Windows clipboard in the app).</summary>
    public IClipboardService Clipboard { get; init; } = new NullClipboardService();

    // ------------------------------------------------------------------ approvals

    private void ShowApproval(ControllerApprovalRequest request)
    {
        var lines = new List<string> { Hebrew ? "AI Menu מבקש לבצע ב-FloatingTools:" : "AI Menu wants to do this in FloatingTools:" };
        foreach (var item in request.Items)
        {
            lines.Add("• " + (Hebrew ? item.Hebrew : item.English));
            if (!string.IsNullOrWhiteSpace(item.Detail)) lines.Add("   “" + item.Detail.Trim() + "”");
            // Only local copies are previewed; whatever goes to an AI provider is shown in full.
            if (item.IsPreview)
                lines.Add(Hebrew
                    ? $"   (מוצגים {item.Detail!.Length} מתוך {item.DetailLength} התווים שיועתקו)"
                    : $"   (showing {item.Detail!.Length} of the {item.DetailLength} characters that will be copied)");

        }

        var entry = new ControllerEntry(ControllerEntryKind.Approval, string.Join("\n", lines)) { Approval = request };
        request.Expired += (_, _) =>
        {
            entry.IsAnswered = true;
            entry.ApprovalOutcome = Hebrew ? "לא התקבלה תשובה בזמן; דבר לא בוצע." : "No answer in time; nothing was done.";
        };
        Add(entry);
        ApprovalShown?.Invoke(this, entry);
    }

    /// <summary>Raised when an approval appears (the view brings it into view and offers its buttons to the keyboard).</summary>
    public event EventHandler<ControllerEntry>? ApprovalShown;

    public string AllowOnceText => Hebrew ? "אישור הפעם" : "Allow once";
    public string AlwaysAllowText => Hebrew ? "תמיד לאשר" : "Always allow";
    public string DenyText => Hebrew ? "דחייה" : "Deny";

    /// <summary>
    /// The owner's answer to an approval. The view calls this only for a click or key press the
    /// owner made on the button (never for a programmatic or UI Automation invoke).
    /// </summary>
    public bool AnswerApproval(ControllerEntry entry, ControllerApprovalAnswer answer)
    {
        if (entry is not { IsApprovalPending: true, Approval: { } request } || !request.TryAnswer(answer)) return false;
        entry.IsAnswered = true;
        entry.ApprovalOutcome = (answer, Hebrew) switch
        {
            (ControllerApprovalAnswer.AllowOnce, false) => "Allowed this time.",
            (ControllerApprovalAnswer.AllowOnce, true) => "אושר הפעם.",
            (ControllerApprovalAnswer.AlwaysAllow, false) => "Always allowed. You can change this in Settings → AI Menu control.",
            (ControllerApprovalAnswer.AlwaysAllow, true) => "יאושר תמיד. אפשר לשנות זאת בהגדרות ← בקרת AI Menu.",
            (_, false) => "Declined; nothing was done.",
            (_, true) => "נדחה; דבר לא בוצע.",
        };
        return true;
    }

    // ------------------------------------------------------------------ selecting and copying

    /// <summary>Choosing messages to copy: each message shows a check box while this is on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionText))]
    private bool _isSelecting;

    public int SelectedCount => Entries.Count(entry => entry.IsSelected);

    public string SelectionText => Hebrew ? $"נבחרו {SelectedCount}" : $"{SelectedCount} selected";
    public string CopyText => Hebrew ? "העתקה" : "Copy";
    public string CopyAllText => Hebrew ? "העתקת השיחה" : "Copy conversation";
    public string SelectMessagesText => Hebrew ? "בחירת הודעות" : "Select messages";
    public string SelectAllText => Hebrew ? "בחירת הכול" : "Select all";
    public string CopySelectedText => Hebrew ? "העתקת הנבחרות" : "Copy selected";
    public string DoneSelectingText => Hebrew ? "סיום" : "Done";
    public string MoreText => Hebrew ? "אפשרויות" : "Options";

    public string AddToNotesText => Hebrew ? "הוספה לפתקים" : "Add to Notes";
    public string AddConversationToNotesText => Hebrew ? "הוספת השיחה לפתקים" : "Add conversation to Notes";
    public string AddSelectedToNotesText => Hebrew ? "הוספת הנבחרות לפתקים" : "Add selected to Notes";

    /// <summary>The shared handoff "Add to Notes" uses (null: not offered).</summary>
    public IToolHandoff? Handoff { get; init; }

    public bool CanAddToNotes => Handoff is not null and not UnavailableToolHandoff;

    /// <summary>"Add to Notes" for the whole conversation, as it is when the choice is made.</summary>
    public INotesDestinationSource? ConversationNotesDestination => field ??= Destination(() => Entries.ToArray());

    /// <summary>"Add to Notes" for the selected messages, as they are when the choice is made.</summary>
    public INotesDestinationSource? SelectedNotesDestination => field ??= Destination(() => Entries.Where(entry => entry.IsSelected).ToArray());

    private INotesDestinationSource? Destination(Func<IReadOnlyList<ControllerEntry>> entries) =>
        CanAddToNotes
            ? new NotesDestinationSource(Handoff!, () => ControllerTranscriptFormat.Build(entries(), Hebrew)?.Markdown ?? string.Empty,
                NotesContentKind.Markdown, ReportNotes)
            : null;

    private void ReportNotes(OperationResult<Guid> result)
    {
        if (!result.Succeeded)
            Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew
                ? "לא נוסף לפתקים: " + (result.Message ?? "הפתקים לא זמינים.")
                : "Not added to Notes: " + (result.Message ?? "Notes isn't available.")));
    }

    /// <summary>
    /// Messages of this conversation for a Controller request (copy or add to a note), exactly as
    /// shown here: all, the last answer, or the selected ones. Null when there are none.
    /// </summary>
    public ControllerTranscript? Transcript(ControllerConversationScope scope)
    {
        IReadOnlyList<ControllerEntry> entries = scope switch
        {
            ControllerConversationScope.LastAnswer => Entries.LastOrDefault(entry => entry.IsAnswer) is { } answer ? [answer] : [],
            ControllerConversationScope.Selected => Entries.Where(entry => entry.IsSelected).ToArray(),
            _ => Entries.ToArray(),
        };
        return ControllerTranscriptFormat.Build(entries, Hebrew);
    }

    [RelayCommand]
    private void CopyEntry(ControllerEntry? entry)
    {
        if (entry is not null && ControllerTranscriptFormat.Build([entry], Hebrew) is { } transcript) Clipboard.SetText(transcript.PlainText);
    }

    [RelayCommand]
    private void CopyConversation()
    {
        if (ControllerTranscriptFormat.Build(Entries.ToArray(), Hebrew) is { } transcript) Clipboard.SetText(transcript.PlainText);
    }

    [RelayCommand]
    private void CopySelected()
    {
        if (ControllerTranscriptFormat.Build(Entries.Where(entry => entry.IsSelected).ToArray(), Hebrew) is { } transcript)
            Clipboard.SetText(transcript.PlainText);
    }

    [RelayCommand]
    private void StartSelecting(ControllerEntry? first)
    {
        IsSelecting = true;
        if (first is not null) first.IsSelected = true;
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionText));
    }

    [RelayCommand]
    private void SelectAll()
    {
        IsSelecting = true;
        foreach (var entry in Entries) entry.IsSelected = true;
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionText));
    }

    [RelayCommand]
    private void StopSelecting()
    {
        foreach (var entry in Entries) entry.IsSelected = false;
        IsSelecting = false;
        OnPropertyChanged(nameof(SelectedCount));
    }

    /// <summary>A message's check box changed (the count follows).</summary>
    public void SelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionText));
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand))]
    private string _draftText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand), nameof(CancelCommand), nameof(NewConversationCommand), nameof(OpenAiMenuCommand))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isWorking;

    /// <summary>True once FloatingTools started applying this instruction's changes (its Controller endpoint answered AI Menu).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isApplying;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommand), nameof(RetryCommand))]
    [NotifyPropertyChangedFor(nameof(RecoveryText), nameof(HasRecovery), nameof(CanTurnOnControl))]
    private ControllerAvailability _availability = ControllerAvailability.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(RecoveryText), nameof(EmptyTitle), nameof(EmptyHint), nameof(Placeholder),
        nameof(UiFlowDirection), nameof(NewConversationText), nameof(TurnOnControlText), nameof(RetryText), nameof(SendText), nameof(StopText), nameof(UndoText),
        nameof(AllowOnceText), nameof(AlwaysAllowText), nameof(DenyText), nameof(SelectionText), nameof(CopyText), nameof(CopyAllText),
        nameof(SelectMessagesText), nameof(SelectAllText), nameof(CopySelectedText), nameof(DoneSelectingText), nameof(MoreText),
        nameof(AddToNotesText), nameof(AddConversationToNotesText), nameof(AddSelectedToNotesText))]
    private ApplicationDisplayLanguage _uiLanguage = ApplicationDisplayLanguage.English;

    private bool Hebrew => UiLanguage == ApplicationDisplayLanguage.Hebrew;

    public FlowDirection UiFlowDirection => Hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string? StatusText => !IsWorking ? null
        : IsApplying ? (Hebrew ? "מחיל ב-FloatingTools…" : "Applying in FloatingTools…")
        : (Hebrew ? "AI Menu עובד על זה…" : "AI Menu is working…");

    public bool HasRecovery => RecoveryText is not null;

    public string? RecoveryText => Availability switch
    {
        // Without an endpoint FloatingTools can't tell "not running" from "access off in AI Menu".
        ControllerAvailability.AiMenuNotRunning => Hebrew
            ? "AI Menu לא פועל, או שהגישה של FloatingTools כבויה ב-AI Menu. הפעילו את AI Menu, הפעילו שם את הגדרות ← FloatingTools ולחצו על נסה שוב."
            : "AI Menu isn't running, or FloatingTools access is off in AI Menu. Start AI Menu, turn on Settings → FloatingTools there, then select Retry.",
        ControllerAvailability.NotAllowedByAiMenu => Hebrew
            ? "AI Menu עדיין לא אישר את FloatingTools הזה. ב-AI Menu פתחו את הגדרות ← FloatingTools, לחצו על אישור ואז על נסה שוב כאן."
            : "AI Menu hasn't allowed this FloatingTools yet. In AI Menu, open Settings → FloatingTools and select Allow, then select Retry here.",
        ControllerAvailability.AiMenuNotReady => Hebrew
            ? "AI Menu מתחיל או נסגר. נסו שוב בעוד רגע."
            : "AI Menu is starting or closing. Try again in a moment.",
        ControllerAvailability.ControlOff => Hebrew
            ? "הבקרה של AI Menu כבויה ב-FloatingTools, לכן AI Menu לא יכול לשנות דבר."
            : "AI Menu control is off in FloatingTools, so AI Menu can't change anything.",
        ControllerAvailability.UntrustedServer => Hebrew
            ? "תוכנה אחרת מזו של AI Menu המוכר ענתה בשמו, לכן דבר לא נשלח. אם העברתם או התקנתם מחדש את AI Menu, לחצו על שכחה ב-FloatingTools ← הגדרות ← בקרת AI Menu ואז על נסה שוב."
            : "A program other than the AI Menu FloatingTools knows answered in its place, so nothing was sent. If you moved or reinstalled AI Menu, select Forget in FloatingTools Settings → AI Menu control, then Retry.",
        ControllerAvailability.NotPaired => Hebrew
            ? "FloatingTools עדיין לא מוצמד ל-AI Menu, לכן דבר לא נשלח. ב-FloatingTools פתחו את הגדרות ← בקרת AI Menu, בדקו את הנתיב המוצג ולחצו על הצמדה, ואז על נסה שוב."
            : "FloatingTools isn't paired with AI Menu yet, so nothing was sent. In FloatingTools Settings → AI Menu control, check the path shown, select Pair, then select Retry.",
        ControllerAvailability.VersionMismatch => Hebrew
            ? "גרסת AI Menu אינה תואמת לגרסה זו של FloatingTools. עדכנו את שתי האפליקציות."
            : "This AI Menu version doesn't match this FloatingTools. Update both apps.",
        _ => null,
    };

    public bool CanTurnOnControl => Availability == ControllerAvailability.ControlOff && _turnOnControl is not null;

    public string EmptyTitle => Hebrew ? "מה לשנות ב-FloatingTools?" : "What should change in FloatingTools?";
    public string EmptyHint => Hebrew
        ? "לדוגמה: \"עגון שמאלה\", \"פתח את פתקים ועבור למצב כהה\". עד שלושה שינויים בכל הוראה. AI Menu מבצע, ואפשר לבטל."
        : "For example: \"dock left\", \"open Notes and switch to dark mode\". Up to three changes per instruction. AI Menu does it, and you can undo.";
    public string Placeholder => Hebrew ? "הוראה ל-AI Menu" : "Instruction for AI Menu";
    public string NewConversationText => Hebrew ? "שיחה חדשה" : "New conversation";
    public string TurnOnControlText => Hebrew ? "הפעלת הבקרה של AI Menu" : "Turn on AI Menu control";
    public string RetryText => Hebrew ? "נסה שוב" : "Retry";
    public string SendText => Hebrew ? "שליחה" : "Send";
    public string StopText => Hebrew ? "עצירה" : "Stop";
    public string UndoText => Hebrew ? "ביטול" : "Undo";

    private AssistantLanguage Language => Hebrew ? AssistantLanguage.He : AssistantLanguage.En;

    /// <summary>The tool was shown: learn whether AI Menu can take instructions (once, quietly).</summary>
    public Task ActivateAsync() => Availability is ControllerAvailability.Unknown or ControllerAvailability.AiMenuNotRunning
        or ControllerAvailability.AiMenuNotReady or ControllerAvailability.ControlOff ? CheckAsync() : Task.CompletedTask;

    /// <summary>Called on the UI thread for each Controller request FloatingTools ran (AI Menu applying a change).</summary>
    public void OnActivity(ControllerActivity activity)
    {
        if (IsWorking) IsApplying = true;
    }

    private bool CanSubmit() => !IsWorking && !IsComposerDetached && !string.IsNullOrWhiteSpace(DraftText)
        && Availability is not (ControllerAvailability.ControlOff or ControllerAvailability.VersionMismatch);

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private Task SubmitAsync() => RunInstructionAsync(DraftText.Trim(), fromDraft: true);

    /// <summary>A clarification's choice is a new instruction in the owner's own words (the choice's text).</summary>
    [RelayCommand]
    private Task ChooseAsync(string? option)
    {
        if (string.IsNullOrWhiteSpace(option) || IsWorking) return Task.CompletedTask;
        return RunInstructionAsync(option, fromDraft: false);
    }

    /// <summary>False when nothing came of it: not sent, refused or failed, so the text is still the owner's to send.</summary>
    private async Task<bool> RunInstructionAsync(string text, bool fromDraft)
    {
        if (text.Length == 0) return false;
        if (text.Length > AssistantProtocol.MaximumTextLength)
        {
            Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew
                ? $"ההוראה ארוכה מדי (עד {AssistantProtocol.MaximumTextLength} תווים)."
                : $"The instruction is too long (up to {AssistantProtocol.MaximumTextLength} characters)."));
            return false;
        }

        // FloatingTools knows its own switch: without it AI Menu could not change anything.
        if (!_controlEnabled())
        {
            Availability = ControllerAvailability.ControlOff;
            return false;
        }

        foreach (var entry in Entries) entry.OptionsSpent = true;
        Add(new ControllerEntry(ControllerEntryKind.Instruction, text));
        if (fromDraft) DraftText = string.Empty;
        var requestId = IAiMenuAssistant.NewRequestId();
        _runningRequestId = requestId;
        IsApplying = false;
        IsWorking = true;
        PermissionsRefused = false;
        AssistantCallResult result;
        var denials = 0;
        // The owner's own instruction: while it runs, AI Menu's process carrying it out may ask for
        // instruction-bound operations (each still under its permission and approval).
        var scope = Instruction?.Begin();
        try
        {
            result = await _assistant.SendAsync(requestId, AssistantOperations.Submit, new AssistantSubmitArguments(text, Language), CancellationToken.None);
        }
        finally
        {
            // Read before the scope ends; the next instruction starts its own count.
            denials = scope is null ? 0 : Instruction!.PermissionDenials;
            scope?.Dispose();
            _runningRequestId = null;
            IsWorking = false;
            IsApplying = false;
            // An approval still open belongs to this instruction only.
            foreach (var pending in Entries.Where(entry => entry.IsApprovalPending).ToArray())
            {
                if (pending.Approval?.TryAnswer(ControllerApprovalAnswer.Deny) != true) continue;
                pending.IsAnswered = true;
                pending.ApprovalOutcome = Hebrew ? "ההוראה הסתיימה; דבר לא בוצע." : "The instruction ended; nothing was done.";
            }
        }

        if (result.Kind == AssistantCallKind.Unavailable)
        {
            // Nothing reached AI Menu: the instruction is offered again in the composer.
            Availability = UnavailableAs(result);
            if (fromDraft && string.IsNullOrWhiteSpace(DraftText)) DraftText = text;
            Add(new ControllerEntry(ControllerEntryKind.Problem, Availability switch
            {
                ControllerAvailability.UntrustedServer => Hebrew ? "לא נשלח: תוכנה שאינה AI Menu המוכר ענתה בשמו." : "Not sent: a program other than the known AI Menu answered.",
                ControllerAvailability.NotPaired => Hebrew ? "לא נשלח: הצמידו קודם את AI Menu בהגדרות ← בקרת AI Menu." : "Not sent: pair with AI Menu first in Settings → AI Menu control.",
                _ => Hebrew ? "לא נשלח: AI Menu לא פועל." : "Not sent: AI Menu isn't running.",
            }));
            return false;
        }

        if (result.Kind == AssistantCallKind.UnknownOutcome)
        {
            Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew
                ? "AI Menu לא ענה. ייתכן שההוראה בוצעה וייתכן שלא; היא לא נשלחה שוב."
                : "AI Menu didn't answer. The instruction may or may not have been carried out; it was not sent again."));
            return true;
        }

        // Refused by AI Menu's access gate before anything ran there: the instruction is offered again.
        if (fromDraft && string.IsNullOrWhiteSpace(DraftText) && result.Response is { } response
            && (AccessAvailability(response) is not null || response is { Status: AssistantStatus.Busy, Code: AssistantAccessCodes.RateLimited }))
            DraftText = text;
        Show(result.Response!);
        NotePermissionDenials(denials);
        return result.Response!.Receipt is not null || result.Response.Status is AssistantStatus.Completed or AssistantStatus.Clarification;
    }

    private static ControllerAvailability UnavailableAs(AssistantCallResult result) =>
        result.Code switch
        {
            PairedAiMenuServer.UntrustedServerCode => ControllerAvailability.UntrustedServer,
            PairedAiMenuServer.NotPairedCode => ControllerAvailability.NotPaired,
            _ => ControllerAvailability.AiMenuNotRunning,
        };

    private bool CanCancel() => IsWorking;

    /// <summary>Asks AI Menu to stop the running instruction. A change already applied stays (and keeps its Undo).</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private async Task CancelAsync()
    {
        if (_runningRequestId is not { } target) return;
        await _assistant.SendAsync(IAiMenuAssistant.NewRequestId(), AssistantOperations.Cancel, new AssistantCancelArguments(target), CancellationToken.None);
    }

    [RelayCommand]
    private async Task UndoAsync(ControllerEntry? entry)
    {
        if (entry is not { CanUndo: true, UndoId: { } undoId } || IsWorking) return;
        entry.IsUndoing = true;
        AssistantCallResult result;
        try
        {
            result = await _assistant.SendAsync(IAiMenuAssistant.NewRequestId(), AssistantOperations.Undo, new AssistantUndoArguments(undoId, Language), CancellationToken.None);
        }
        finally
        {
            entry.IsUndoing = false;
        }

        switch (result.Kind)
        {
            case AssistantCallKind.Unavailable:
                // Nothing reached AI Menu: the handle still works later.
                Availability = UnavailableAs(result);
                Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew ? "לא בוטל: AI Menu לא פועל." : "Not undone: AI Menu isn't running."));
                return;
            case AssistantCallKind.UnknownOutcome:
                entry.UndoId = null;
                Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew
                    ? "AI Menu לא ענה. ייתכן שהביטול בוצע וייתכן שלא; הוא לא נשלח שוב."
                    : "AI Menu didn't answer. The undo may or may not have happened; it was not sent again."));
                return;
        }

        var response = result.Response!;
        // AI Menu returns the handle only while something under it can still be put back.
        // A busy AI Menu, or one whose access gate refused before running anything, keeps the handle.
        entry.UndoId = response.Status == AssistantStatus.Busy || AccessAvailability(response) is not null ? undoId : response.Receipt?.UndoId;
        Show(response, undoOf: entry);
    }

    private bool CanStartNewConversation() => !IsWorking;

    [RelayCommand(CanExecute = nameof(CanStartNewConversation))]
    private async Task NewConversationAsync()
    {
        var result = await _assistant.SendAsync(IAiMenuAssistant.NewRequestId(), AssistantOperations.Reset, new AssistantEmptyArguments(), CancellationToken.None);
        if (result is { Kind: AssistantCallKind.Answered, Response.Status: AssistantStatus.Completed } || result.Kind == AssistantCallKind.Unavailable)
        {
            // Without AI Menu there is nothing to reset there; the visible conversation starts over either way.
            Entries.Clear();
            if (result.Kind == AssistantCallKind.Unavailable) Availability = UnavailableAs(result);
        }
        else
        {
            Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew ? "AI Menu עדיין עובד; נסו שוב בעוד רגע." : "AI Menu is still working; try again in a moment."));
        }
    }

    private bool CanRetry() => !_checking && !IsOpeningAiMenu && Availability != ControllerAvailability.Ready;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => CheckAsync();

    [RelayCommand]
    private async Task TurnOnControlAsync()
    {
        if (_turnOnControl is null) return;
        _turnOnControl();
        await CheckAsync();
    }

    /// <summary>One hello: is AI Menu there, ready, and speaking this version? Never starts it.</summary>
    public async Task CheckAsync()
    {
        if (_checking) return;
        _checking = true;
        RetryCommand.NotifyCanExecuteChanged();
        try
        {
            if (!_controlEnabled())
            {
                Availability = ControllerAvailability.ControlOff;
                return;
            }

            var result = await _assistant.SendAsync(IAiMenuAssistant.NewRequestId(), AssistantOperations.Hello, new AssistantEmptyArguments(), CancellationToken.None);
            Availability = result switch
            {
                { Kind: AssistantCallKind.Unavailable } => UnavailableAs(result),
                { Kind: AssistantCallKind.Answered, Response.Status: AssistantStatus.UnsupportedVersion } => ControllerAvailability.VersionMismatch,
                { Kind: AssistantCallKind.Answered, Response.Hello: { } hello } when !hello.ProtocolVersions.Contains(AssistantProtocol.Version) => ControllerAvailability.VersionMismatch,
                // Busy with an instruction (perhaps one sent before a tool switch) is still ready.
                { Kind: AssistantCallKind.Answered, Response.Status: AssistantStatus.Completed, Response.Hello: not null } => ControllerAvailability.Ready,
                { Kind: AssistantCallKind.Answered, Response: { } refused } when AccessAvailability(refused) is { } access => access,
                { Kind: AssistantCallKind.Answered, Response.Status: AssistantStatus.Unavailable } => ControllerAvailability.AiMenuNotReady,
                _ => ControllerAvailability.AiMenuNotRunning,
            };
        }
        finally
        {
            _checking = false;
            RetryCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// AI Menu's access answers (given before anything runs there): not allowed, or access off. Null
    /// for any other answer.
    /// </summary>
    private static ControllerAvailability? AccessAvailability(AssistantResponse response) => (response.Status, response.Code) switch
    {
        (AssistantStatus.Refused, AssistantAccessCodes.ClientNotAllowed or AssistantAccessCodes.UnknownClient) => ControllerAvailability.NotAllowedByAiMenu,
        (AssistantStatus.Unavailable, AssistantAccessCodes.IntegrationOff) => ControllerAvailability.AiMenuNotRunning,
        _ => null,
    };

    /// <summary>Turns one answer into conversation lines (and the availability it implies).</summary>
    private void Show(AssistantResponse response, ControllerEntry? undoOf = null)
    {
        if (AccessAvailability(response) is { } access)
        {
            // A short line here; what to do is in the recovery strip under the conversation.
            Availability = access;
            var notAllowed = access == ControllerAvailability.NotAllowedByAiMenu;
            Add(new ControllerEntry(ControllerEntryKind.Problem, (undoOf is null, notAllowed, Hebrew) switch
            {
                (true, true, false) => "Not sent: AI Menu hasn't allowed this FloatingTools.",
                (true, true, true) => "לא נשלח: AI Menu לא אישר את FloatingTools הזה.",
                (true, false, false) => "Not sent: FloatingTools access is off in AI Menu.",
                (true, false, true) => "לא נשלח: הגישה של FloatingTools כבויה ב-AI Menu.",
                (false, true, false) => "Not undone: AI Menu hasn't allowed this FloatingTools.",
                (false, true, true) => "לא בוטל: AI Menu לא אישר את FloatingTools הזה.",
                (false, false, false) => "Not undone: FloatingTools access is off in AI Menu.",
                (false, false, true) => "לא בוטל: הגישה של FloatingTools כבויה ב-AI Menu.",
            }));
            return;
        }

        if (response is { Status: AssistantStatus.Busy, Code: AssistantAccessCodes.RateLimited })
        {
            Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew
                ? "AI Menu עוצר לרגע הוראות מ-FloatingTools: נשלחו יותר מדי בזמן קצר. נסו שוב בעוד דקה."
                : "AI Menu is pausing instructions from FloatingTools: too many were sent in a short time. Try again in a minute."));
            return;
        }

        switch (response.Status)
        {
            case AssistantStatus.UnsupportedVersion:
                Availability = ControllerAvailability.VersionMismatch;
                return;
            case AssistantStatus.Unavailable:
                Availability = ControllerAvailability.AiMenuNotReady;
                Add(new ControllerEntry(ControllerEntryKind.Problem, RecoveryText!));
                return;
            case AssistantStatus.Busy:
                Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew ? "AI Menu עדיין עובד על הוראה קודמת." : "AI Menu is still working on an earlier instruction."));
                return;
            case AssistantStatus.Cancelled:
                Availability = ControllerAvailability.Ready;
                if (response.Receipt is null)
                {
                    Add(new ControllerEntry(ControllerEntryKind.Notice, Hebrew ? "נעצר." : "Stopped."));
                    return;
                }
                break;
            case AssistantStatus.InvalidInput or AssistantStatus.UnsupportedOperation:
                Add(new ControllerEntry(ControllerEntryKind.Problem, Hebrew ? "AI Menu לא יכול היה לקרוא את הבקשה." : "AI Menu couldn't read the request."));
                return;
        }

        Availability = ControllerAvailability.Ready;
        if (response.Status == AssistantStatus.Failed && response.Receipt is null)
        {
            Add(new ControllerEntry(ControllerEntryKind.Problem, FailureText(response.Code, response.Answer)));
            return;
        }

        if (response.Status == AssistantStatus.Clarification && response.Clarification is { } clarification)
        {
            Add(new ControllerEntry(ControllerEntryKind.Question, clarification.Question, clarification.Options));
            return;
        }

        if (!string.IsNullOrWhiteSpace(response.Answer) && response.Receipt is null)
            Add(new ControllerEntry(response.Status == AssistantStatus.Refused ? ControllerEntryKind.Notice : ControllerEntryKind.Answer, response.Answer.Trim()));
        else if (response.Status == AssistantStatus.Refused && response.Receipt is null)
            Add(new ControllerEntry(ControllerEntryKind.Notice, RefusalText(response.Code)));

        if (response.Receipt is { } receipt)
        {
            if (undoOf is not null)
            {
                Add(new ControllerEntry(receipt.Outcome is AssistantOutcome.Undone ? ControllerEntryKind.Receipt : ControllerEntryKind.Problem,
                    receipt.Text, outcome: receipt.Outcome));
                return;
            }

            if (!string.IsNullOrWhiteSpace(response.Answer))
                Add(new ControllerEntry(ControllerEntryKind.Answer, response.Answer.Trim()));
            Add(new ControllerEntry(receipt.Outcome is AssistantOutcome.Applied or AssistantOutcome.Undone ? ControllerEntryKind.Receipt : ControllerEntryKind.Problem,
                receipt.Text, undoId: receipt.UndoId, outcome: receipt.Outcome));
        }
    }

    private string FailureText(string? code, string? detail) => code switch
    {
        "provider_credentials" => Hebrew ? "למודל של AI Menu חסר מפתח תקין. בדקו את ההגדרות של AI Menu." : "AI Menu's model has no valid key. Check AI Menu's settings.",
        "provider_busy" => Hebrew ? "ספק ה-AI עמוס כרגע. נסו שוב בעוד רגע." : "The AI provider is busy right now. Try again in a moment.",
        "provider_timeout" => Hebrew ? "ספק ה-AI לא ענה בזמן." : "The AI provider didn't answer in time.",
        "provider_network" => Hebrew ? "AI Menu לא הצליח להגיע לספק ה-AI." : "AI Menu couldn't reach the AI provider.",
        _ => string.IsNullOrWhiteSpace(detail) ? (Hebrew ? "AI Menu לא הצליח להשלים את ההוראה." : "AI Menu couldn't complete the instruction.") : detail.Trim(),
    };

    private string RefusalText(string? code) => code switch
    {
        "nothing_to_undo" => Hebrew ? "אין מה לבטל." : "There's nothing to undo.",
        // AI Menu's plan did not pass its own checks, so nothing reached FloatingTools.
        "invalid_plan" => Hebrew
            ? "AI Menu לא הצליח להפוך את זה לפעולה תקינה של FloatingTools, ולכן דבר לא נשלח ולא שונה. נסו לנסח אחרת."
            : "AI Menu couldn't turn that into a valid FloatingTools action, so nothing was sent or changed. Try wording it another way.",
        _ => Hebrew ? "זה לא זמין מה-Controller; דבר לא שונה." : "That isn't available from the Controller; nothing was changed.",
    };

    /// <summary>The conversation keeps its newest messages (copying and Notes use exactly these).</summary>
    public const int MaximumEntries = 200;

    private void Add(ControllerEntry entry)
    {
        // A long session keeps the newest lines (the conversation itself lives in AI Menu).
        while (Entries.Count >= MaximumEntries) Entries.RemoveAt(0);
        entry.NotesDestination ??= Destination(() => [entry]);
        Entries.Add(entry);
    }
}
