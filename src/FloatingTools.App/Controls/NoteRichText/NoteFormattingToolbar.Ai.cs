using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// Contextual AI in the formatting toolbar. The AI modes take the formatting controls' place
/// inside the same strip: while they show, the strip keeps the exact size it had as the
/// formatting toolbar (its width and height are locked), so entering and leaving AI changes
/// the controls and nothing else; placement is computed from the selection and that size, so
/// the strip does not move either.
///
/// Modes: AI actions (Back, Rewrite, Correct, Translate, Formula, Other, packed together from
/// the leading edge; actions that do not fit a narrow strip go behind a "more" button),
/// a custom instruction (Back, input, Send), a target-language choice, and processing
/// (Back cancels). A result opens in the toolbar's flyout surface beside the strip: a preview
/// with Replace / Insert below, or an answer to read. The note changes only on Replace or
/// Insert below.
///
/// The selection: an AI session is bound to the editor, its text block, the saved range and
/// the saved text at the moment AI was opened. A result is applied only while all of them
/// are unchanged (never to another note, another block or edited text), exactly once, as one
/// undo step. A new selection, an edit, another note or a hidden page ends the session and
/// cancels the request in flight.
/// </summary>
public sealed partial class NoteFormattingToolbar
{
    /// <summary>What the strip shows.</summary>
    internal enum ToolbarMode { Formatting, AiActions, AiCustom, AiLanguage, AiBusy }

    /// <summary>The Notes AI of the editors below an element (set on the Notes view; null: no AI button).</summary>
    public static readonly DependencyProperty AssistantProperty = DependencyProperty.RegisterAttached(
        "Assistant", typeof(NoteAiAssistant), typeof(NoteFormattingToolbar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetAssistant(DependencyObject root, NoteAiAssistant? assistant) => root.SetValue(AssistantProperty, assistant);

    public static NoteAiAssistant? GetAssistant(DependencyObject element) => element.GetValue(AssistantProperty) as NoteAiAssistant;

    /// <summary>Puts text on the clipboard (tests stand in for the system clipboard).</summary>
    internal static Func<string, bool> CopyText { get; set; } = CopyToClipboard;

    private const double ResultWidth = 264;
    private const double ResultListHeight = 180;
    private const double PreviewFontSize = 13;

    private sealed record AiSession(
        NoteRichTextEditor Editor,
        TextNoteBlock? Block,
        int Start,
        int Length,
        string Text,
        IReadOnlyList<InlineMathSpan> Selection,
        string Portable)
    {
        /// <summary>The same block still holds the same text in a live editor: the range means what it meant.</summary>
        public bool IsCurrent => IsUsable(Editor) && ReferenceEquals(Editor.AttachedBlock, Block) && Editor.Text == Text;

        public bool Matches(NoteRichTextEditor editor) =>
            ReferenceEquals(Editor, editor) && IsCurrent && Start == editor.SelectionStart && Length == editor.SelectionLength;
    }

    private AiSession? _ai;
    private Size _aiFootprint;
    private ToolbarMode _aiReturnMode = ToolbarMode.AiActions;
    private CancellationTokenSource? _aiRequest;
    private int _aiRequestId;
    private NoteAiAction _aiAction;
    private string? _aiInstruction;
    private string? _aiTargetLanguage;
    private NoteAiOutcome? _aiOutcome;
    private int _aiChosenFormula;
    private bool _aiApplied;
    private IReadOnlyList<NoteAiAction> _aiOverflow = [];

    internal ToolbarMode Mode { get; private set; }

    /// <summary>The result the flyout shows (null when none).</summary>
    internal NoteAiOutcome? AiOutcome => _aiOutcome;

    internal bool IsAiBusy => Mode == ToolbarMode.AiBusy;

    /// <summary>AI actions behind the "more" button in a narrow strip.</summary>
    internal IReadOnlyList<NoteAiAction> AiOverflow => _aiOverflow;

    internal int ChosenFormula => _aiChosenFormula;

    private NoteAiAssistant? Assistant => GetAssistant(_host);

    private NoteAiStrings Strings => Assistant?.Strings ?? NoteAiStrings.EnglishStrings;

    // ------------------------------------------------------------------ entering and leaving

    private void UpdateAiAvailability()
    {
        var available = Assistant is not null;
        AiButton.Visibility = AiSeparator.Visibility = Shown(available);
        if (!available) return;
        var strings = Strings;
        AiButton.ToolTip = strings.AiToolTip;
        AutomationProperties.SetName(AiButton, strings.Ai);
    }

    private void AiButton_OnClick(object sender, RoutedEventArgs e) => EnterAi();

    /// <summary>The AI actions take the formatting controls' place, for the selection the toolbar is shown for.</summary>
    internal bool EnterAi()
    {
        if (Assistant is null || _editor is not { } editor || _target is not { } target || !IsUsable(editor) || editor.Text != target.Text)
            return false;
        CloseFlyout(refocus: true);
        if (!target.Matches(editor))
        {
            if (editor.IsKeyboardFocusWithin)
            {
                if (!HasProse(editor)) return false;
                _target = Snapshot.Of(editor);
            }
            else
            {
                editor.Select(target.Start, target.Length);
            }
        }

        var selection = editor.SelectionSpans();
        _ai = new AiSession(editor, editor.AttachedBlock, editor.SelectionStart, editor.SelectionLength, editor.Text, selection,
            NoteAiAssistant.PortableText(selection));
        // The strip's size as the formatting toolbar: every AI mode is laid out inside it.
        Strip.UpdateLayout();
        _aiFootprint = Strip.ActualWidth > 0 ? new Size(Strip.ActualWidth, Strip.ActualHeight) : Strip.DesiredSize;
        AiInstruction.Text = string.Empty;
        SetMode(ToolbarMode.AiActions);
        if (IsKeyboardMode) FirstAiControl().Focus();
        return true;
    }

    /// <summary>Back to the formatting controls: the request in flight is cancelled, the selection stays.</summary>
    internal void ExitAi(bool refocus)
    {
        if (Mode == ToolbarMode.Formatting) return;
        var hadKeyboard = IsKeyboardFocusWithin;
        CancelAiRequest();
        if (OpenFlyout is ToolbarFlyout.AiResult or ToolbarFlyout.AiMore) CloseFlyout(refocus: false);
        // The keyboard leaves the AI controls before they go, never by their disappearing.
        StripButtons.Visibility = Visibility.Visible;
        if (hadKeyboard)
        {
            if (IsKeyboardMode && refocus) AiButton.Focus();
            else _ai?.Editor.TakeKeyboardBackFromInspector();
        }

        ResetAi();
        UpdatePlacement();
    }

    /// <summary>Ends the AI session without touching the keyboard (the toolbar is hiding, or the selection changed).</summary>
    private void ResetAi()
    {
        CancelAiRequest();
        _ai = null;
        _aiOutcome = null;
        _aiApplied = false;
        _aiInstruction = null;
        _aiTargetLanguage = null;
        _aiOverflow = [];
        if (OpenFlyout is ToolbarFlyout.AiResult or ToolbarFlyout.AiMore)
        {
            OpenFlyout = ToolbarFlyout.None;
            Flyout.Visibility = Visibility.Collapsed;
            FlyoutBounds = Rect.Empty;
        }

        if (Mode == ToolbarMode.Formatting) return;
        Mode = ToolbarMode.Formatting;
        AiProgress.IsIndeterminate = false;
        StripButtons.Visibility = Visibility.Visible;
        AiStrip.Visibility = Visibility.Collapsed;
        Strip.ClearValue(WidthProperty);
        Strip.ClearValue(HeightProperty);
        AiInstruction.Text = string.Empty;
    }

    private void SetMode(ToolbarMode mode)
    {
        Mode = mode;
        var ai = mode != ToolbarMode.Formatting;
        if (ai)
        {
            Strip.Width = _aiFootprint.Width;
            Strip.Height = _aiFootprint.Height;
            ApplyAiStrings();
        }
        else
        {
            Strip.ClearValue(WidthProperty);
            Strip.ClearValue(HeightProperty);
        }

        AiStrip.Visibility = Shown(ai);
        StripButtons.Visibility = Shown(!ai);
        AiActions.Visibility = Shown(mode == ToolbarMode.AiActions);
        AiCustom.Visibility = Shown(mode == ToolbarMode.AiCustom);
        AiLanguages.Visibility = Shown(mode == ToolbarMode.AiLanguage);
        AiBusy.Visibility = Shown(mode == ToolbarMode.AiBusy);
        AiProgress.IsIndeterminate = mode == ToolbarMode.AiBusy;
        if (ai)
        {
            var strings = Strings;
            var back = mode switch
            {
                ToolbarMode.AiActions => strings.BackToFormatting,
                ToolbarMode.AiBusy => strings.Cancel,
                _ => strings.Back,
            };
            AiBackButton.ToolTip = back;
            AutomationProperties.SetName(AiBackButton, back);
            // Cancel is a cross; Back points to where the reading direction came from.
            AiBackIcon.Text = mode == ToolbarMode.AiBusy ? "" : strings.IsRightToLeft ? "" : "";
        }

        if (mode == ToolbarMode.AiActions) FitAiActions();
        UpdateAiActionStates();
        UpdatePlacement();
    }

    private void ApplyAiStrings()
    {
        var strings = Strings;
        var direction = strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        AiStrip.FlowDirection = direction;
        AiResultPanel.FlowDirection = direction;
        AiMoreOptions.FlowDirection = direction;
        foreach (var (button, action) in AiActionButtons())
        {
            button.Content = strings.Label(action);
            button.ToolTip = strings.ToolTip(action);
            AutomationProperties.SetName(button, strings.Label(action));
        }

        AiMoreButton.ToolTip = strings.More;
        AutomationProperties.SetName(AiMoreButton, strings.More);
        AiInstruction.Tag = strings.InstructionHint;
        AutomationProperties.SetName(AiInstruction, strings.InstructionName);
        AiSendButton.ToolTip = strings.Send;
        AutomationProperties.SetName(AiSendButton, strings.Send);
        AiSendIcon.RenderTransformOrigin = new Point(0.5, 0.5);
        AiSendIcon.RenderTransform = strings.IsRightToLeft ? new ScaleTransform(-1, 1) : Transform.Identity;
        AiBusyLabel.Text = strings.Working;
        AiLanguageLabel.Text = strings.TranslateTo;
        // The two buttons are my language and my second language (Hebrew and English by default).
        var languages = Assistant?.Languages ?? Services.Languages.LanguagePreferences.Default;
        Label(AiHebrewButton, Assistant?.DisplayName(languages.Primary) ?? strings.Hebrew, null);
        Label(AiEnglishButton, Assistant?.DisplayName(languages.Secondary) ?? strings.English, null);
        Label(AiReplaceButton, strings.Replace, strings.ReplaceToolTip);
        Label(AiInsertButton, strings.InsertBelow, strings.InsertBelowToolTip);
        Label(AiCopyButton, strings.Copy, null);
        Label(AiQuickChatButton, strings.QuickChat, strings.QuickChatToolTip);
        Label(AiRetryButton, strings.Retry, null);
        AiSettingsButton.Content = strings.Settings;
        if (_aiOutcome is NoteAiOutcome.Notice shown) DescribeAiSettings(shown);
        AutomationProperties.SetName(AiResultPanel, strings.ResultName);
        if (AiInstruction.Text.Length == 0) AiInstruction.FlowDirection = direction;

        static void Label(NoteFormattingToolbarButton button, string text, string? toolTip)
        {
            button.Content = text;
            button.ToolTip = toolTip;
            AutomationProperties.SetName(button, text);
        }
    }

    private IEnumerable<(NoteFormattingToolbarButton Button, NoteAiAction Action)> AiActionButtons() =>
    [
        (AiRewriteButton, NoteAiAction.Rewrite), (AiCorrectButton, NoteAiAction.Correct), (AiTranslateButton, NoteAiAction.Translate),
        (AiFormulaButton, NoteAiAction.Formula), (AiOtherButton, NoteAiAction.Custom),
    ];

    private NoteFormattingToolbarButton ButtonFor(NoteAiAction action) =>
        AiActionButtons().First(item => item.Action == action).Button;

    /// <summary>
    /// The actions inside the locked width, next to each other: when the labels do not all fit
    /// (a narrow page, longer words), the last ones move behind the "more" button. Nothing is
    /// ever clipped and the strip never grows.
    /// </summary>
    private void FitAiActions()
    {
        var buttons = AiActionButtons().ToList();
        foreach (var (button, _) in buttons) button.Visibility = Visibility.Visible;
        AiMoreButton.Visibility = Visibility.Collapsed;
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        AiBackButton.InvalidateMeasure();
        AiBackButton.Measure(infinite);
        var chrome = Strip.Padding.Left + Strip.Padding.Right + Strip.BorderThickness.Left + Strip.BorderThickness.Right;
        var room = Strip.Width - chrome - Outer(AiBackButton);
        var overflow = new List<NoteAiAction>();
        while (true)
        {
            // Labels may have changed (another language): the row is measured anew, not from its last size.
            AiActions.InvalidateMeasure();
            AiActions.Measure(infinite);
            if (AiActions.DesiredSize.Width <= room + 0.5) break;
            var last = buttons.LastOrDefault(item => item.Button.Visibility == Visibility.Visible);
            if (last.Button is null) break;
            last.Button.Visibility = Visibility.Collapsed;
            AiMoreButton.Visibility = Visibility.Visible;
            overflow.Insert(0, last.Action);
        }

        _aiOverflow = overflow;

        static double Outer(FrameworkElement element) => element.DesiredSize.Width;
    }

    private void UpdateAiActionStates()
    {
        foreach (var (button, action) in AiActionButtons())
        {
            button.State = OpenFlyout == ToolbarFlyout.AiResult && action == _aiAction && _aiOutcome is not null
                ? FormattingButtonState.On
                : FormattingButtonState.Off;
        }

        AiMoreButton.State = OpenFlyout == ToolbarFlyout.AiMore ? FormattingButtonState.On : FormattingButtonState.Off;
    }

    private IInputElement FirstAiControl() => Mode switch
    {
        ToolbarMode.AiActions => AiRewriteButton,
        ToolbarMode.AiCustom => AiInstruction,
        ToolbarMode.AiLanguage => AiHebrewButton,
        _ => AiBackButton,
    };

    // ------------------------------------------------------------------ strip controls

    private void AiBackButton_OnClick(object sender, RoutedEventArgs e) => AiBack();

    /// <summary>Back: one step out of the current AI state (the same step Esc takes).</summary>
    internal void AiBack()
    {
        switch (Mode)
        {
            case ToolbarMode.AiBusy:
                CancelAiRequestAndReturn();
                break;
            case ToolbarMode.AiCustom or ToolbarMode.AiLanguage:
                ReturnToActions(Mode == ToolbarMode.AiCustom ? AiOtherButton : AiTranslateButton);
                break;
            case ToolbarMode.AiActions:
                ExitAi(refocus: true);
                break;
        }
    }

    private void ReturnToActions(NoteFormattingToolbarButton origin)
    {
        var hadKeyboard = IsKeyboardFocusWithin;
        if (OpenFlyout == ToolbarFlyout.AiResult) CloseFlyout(refocus: false);
        // The keyboard waits on Back (always shown) while the controls change under it.
        if (hadKeyboard && IsKeyboardMode) AiBackButton.Focus();
        else if (hadKeyboard) _ai?.Editor.TakeKeyboardBackFromInspector();
        SetMode(ToolbarMode.AiActions);
        if (hadKeyboard && IsKeyboardMode) (origin.Visibility == Visibility.Visible ? origin : (IInputElement)AiMoreButton).Focus();
    }

    private void AiAction_OnClick(object sender, RoutedEventArgs e)
    {
        var match = AiActionButtons().FirstOrDefault(item => ReferenceEquals(item.Button, sender));
        if (match.Button is not null) RunAiAction(match.Action);
    }

    /// <summary>A quick action from the strip (or from the "more" list).</summary>
    internal void RunAiAction(NoteAiAction action)
    {
        if (_ai is not { } session || Mode == ToolbarMode.AiBusy) return;
        switch (action)
        {
            case NoteAiAction.Custom:
                if (OpenFlyout is ToolbarFlyout.AiResult or ToolbarFlyout.AiMore) CloseFlyout(refocus: false);
                SetMode(ToolbarMode.AiCustom);
                FocusAi(AiInstruction);
                break;
            case NoteAiAction.Translate when TranslationTargetFor(session.Portable) is null:
            {
                // Too mixed to say which way: the user chooses, nothing is guessed.
                var hadKeyboard = IsKeyboardFocusWithin;
                if (OpenFlyout is ToolbarFlyout.AiResult or ToolbarFlyout.AiMore) CloseFlyout(refocus: false);
                if (hadKeyboard && IsKeyboardMode) AiBackButton.Focus();
                SetMode(ToolbarMode.AiLanguage);
                if (hadKeyboard && IsKeyboardMode) AiHebrewButton.Focus();
                break;
            }
            case NoteAiAction.Translate:
                StartAiRequest(action, null, TranslationTargetFor(session.Portable));
                break;
            default:
                StartAiRequest(action, null, null);
                break;
        }
    }

    private void AiLanguage_OnClick(object sender, RoutedEventArgs e) =>
        ChooseTranslationTarget(ReferenceEquals(sender, AiHebrewButton) ? PairLanguages.Primary : PairLanguages.Secondary);

    private Services.Languages.LanguagePreferences PairLanguages =>
        Assistant?.Languages ?? Services.Languages.LanguagePreferences.Default;

    private string? TranslationTargetFor(string text) =>
        Assistant?.TranslationTargetFor(text) ?? NoteAiAssistant.TranslationTarget(text);

    internal void ChooseTranslationTarget(string language)
    {
        if (Mode != ToolbarMode.AiLanguage) return;
        _aiReturnMode = ToolbarMode.AiActions;
        StartAiRequest(NoteAiAction.Translate, null, language);
    }

    private void AiMoreButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (OpenFlyout == ToolbarFlyout.AiMore)
        {
            CloseFlyout(refocus: true);
            return;
        }

        var strings = Strings;
        AiMoreOptions.ItemsSource = _aiOverflow.Select(action => new ToolbarOption(strings.Label(action), action, false)).ToList();
        OpenAiFlyout(ToolbarFlyout.AiMore);
        if (IsKeyboardMode) FocusAi(CurrentOption(AiMoreOptions));
    }

    private void AiSendButton_OnClick(object sender, RoutedEventArgs e) => SendInstruction();

    private void AiInstruction_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        SendInstruction();
    }

    private void AiInstruction_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        // Empty: the hint reads in the interface's direction; with text, in the text's own.
        if (AiInstruction.Text.Length == 0)
            AiInstruction.FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }

    /// <summary>Sends the typed instruction (Enter, or the Send button). An empty one does nothing.</summary>
    internal bool SendInstruction()
    {
        if (Mode != ToolbarMode.AiCustom || string.IsNullOrWhiteSpace(AiInstruction.Text)) return false;
        return StartAiRequest(NoteAiAction.Custom, AiInstruction.Text.Trim(), null);
    }

    private void FocusAi(IInputElement? element)
    {
        if (element is null) return;
        element.Focus();
        if (element is TextBox box) box.SelectAll();
        // An element that has just been shown may not take the keyboard until it is laid out.
        if (!element.IsKeyboardFocused)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (element is UIElement { IsVisible: true }) element.Focus();
            });
        }
    }

    // ------------------------------------------------------------------ requests

    /// <summary>One request at a time: while one runs, the action buttons are not there to press.</summary>
    private bool StartAiRequest(NoteAiAction action, string? instruction, string? targetLanguage)
    {
        if (Assistant is not { } assistant || _ai is not { } session || Mode == ToolbarMode.AiBusy) return false;
        if (!session.IsCurrent)
        {
            Hide();
            return false;
        }

        var hadKeyboard = IsKeyboardFocusWithin;
        if (OpenFlyout is ToolbarFlyout.AiResult or ToolbarFlyout.AiMore) CloseFlyout(refocus: false);
        _aiOutcome = null;
        _aiApplied = false;
        _aiAction = action;
        _aiInstruction = instruction;
        _aiTargetLanguage = targetLanguage;
        _aiReturnMode = Mode == ToolbarMode.AiCustom ? ToolbarMode.AiCustom : ToolbarMode.AiActions;
        if (hadKeyboard)
        {
            // The keyboard stays in the toolbar, on Back (now Cancel), while the controls change.
            IsKeyboardMode = true;
            AiBackButton.Focus();
        }

        SetMode(ToolbarMode.AiBusy);
        var request = new CancellationTokenSource();
        _aiRequest = request;
        var id = ++_aiRequestId;
        _ = RunAiRequestAsync(assistant, session, id, action, instruction, targetLanguage, request.Token);
        return true;
    }

    /// <summary>The request in flight, for tests to await.</summary>
    internal Task AiRequestTask { get; private set; } = Task.CompletedTask;

    private Task RunAiRequestAsync(
        NoteAiAssistant assistant, AiSession session, int id, NoteAiAction action, string? instruction, string? targetLanguage, CancellationToken token)
    {
        var task = Run();
        AiRequestTask = task;
        return task;

        async Task Run()
        {
            NoteAiOutcome outcome;
            try
            {
                outcome = await assistant.RunAsync(action, session.Selection, instruction, targetLanguage, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                outcome = new NoteAiOutcome.Notice(assistant.Strings.InvalidResponse, IsError: true, NoteAiFailureKind.InvalidResponse);
            }

            if (!IsCurrentRequest(id, session)) return;
            string? note = null;
            if (outcome is NoteAiOutcome.Answer { IsLong: true } answer && assistant.CanOpenInQuickChat)
            {
                // A long explanation is read in Quick Chat, with the answer already made.
                var opened = await assistant.OpenInQuickChatAsync(instruction ?? assistant.Strings.Label(action), session.Portable, answer.Text);
                if (!IsCurrentRequest(id, session)) return;
                if (opened)
                {
                    FinishAiRequest();
                    ExitAi(refocus: true);
                    return;
                }

                note = assistant.Strings.QuickChatBusy;
            }

            FinishAiRequest();
            if (!session.IsCurrent)
            {
                Hide();
                return;
            }

            ShowAiResult(outcome, note);
        }
    }

    private bool IsCurrentRequest(int id, AiSession session) =>
        id == _aiRequestId && ReferenceEquals(_ai, session) && Mode == ToolbarMode.AiBusy;

    private void FinishAiRequest()
    {
        _aiRequest?.Dispose();
        _aiRequest = null;
    }

    private void CancelAiRequest()
    {
        _aiRequestId++; // whatever is still in flight is no longer anyone's
        if (_aiRequest is not { } request) return;
        _aiRequest = null;
        try
        {
            request.Cancel();
        }
        finally
        {
            request.Dispose();
        }
    }

    private void CancelAiRequestAndReturn()
    {
        var hadKeyboard = IsKeyboardFocusWithin;
        CancelAiRequest();
        SetMode(_aiReturnMode);
        if (!hadKeyboard) return;
        if (Mode == ToolbarMode.AiCustom) FocusAi(AiInstruction);
        else VisibleOrMore(ButtonFor(_aiAction)).Focus();
    }

    private IInputElement VisibleOrMore(NoteFormattingToolbarButton button) =>
        button.Visibility == Visibility.Visible ? button : AiMoreButton.Visibility == Visibility.Visible ? AiMoreButton : AiBackButton;

    // ------------------------------------------------------------------ the result

    private void ShowAiResult(NoteAiOutcome outcome, string? note)
    {
        if (_ai is not { } session) return;
        var hadKeyboard = IsKeyboardFocusWithin;
        var strings = Strings;
        _aiOutcome = outcome;
        _aiChosenFormula = 0;
        _aiApplied = false;
        SetMode(_aiReturnMode);

        var canEdit = !session.Editor.IsReadOnly && session.Editor.CanFormat;
        var edit = outcome is NoteAiOutcome.Edit or NoteAiOutcome.Formulas;
        var answer = outcome as NoteAiOutcome.Answer;
        var notice = outcome as NoteAiOutcome.Notice;
        AiReplaceButton.Visibility = Shown(edit);
        AiInsertButton.Visibility = Shown(edit || answer is not null);
        AiReplaceButton.IsEnabled = AiInsertButton.IsEnabled = canEdit;
        AiCopyButton.Visibility = Shown(answer is not null);
        AiQuickChatButton.Visibility = Shown(answer is not null && Assistant is { CanOpenInQuickChat: true });
        AiRetryButton.Visibility = Shown(notice is { IsError: true, Failure: not null });
        DescribeAiSettings(notice);
        AiCloseButton.Content = edit ? strings.Cancel : strings.Close;
        AutomationProperties.SetName(AiCloseButton, edit ? strings.Cancel : strings.Close);

        AiResultText.Inlines.Clear();
        AiResultText.ClearValue(TextBlock.ForegroundProperty);
        AiFormulaChoices.ItemsSource = null;
        AiFormulaChoices.Visibility = Visibility.Collapsed;
        AiResultText.Visibility = Visibility.Visible;
        switch (outcome)
        {
            case NoteAiOutcome.Edit replacement:
                ShowPreview(replacement.Spans);
                break;
            case NoteAiOutcome.Formulas formulas:
                AiResultText.Visibility = Shown(formulas.Alternatives.Count > 1);
                SetResultText(strings.ChooseFormula, strings.IsRightToLeft);
                AiResultText.Foreground = (Brush)FindResource("NotesPaperMutedInk");
                ShowFormulaChoices(formulas);
                if (formulas.Local) note = strings.ConvertedLocally;
                break;
            case NoteAiOutcome.Answer reply:
                SetResultText(reply.Text, null);
                break;
            case NoteAiOutcome.Notice message:
                SetResultText(message.Text, null);
                if (message.IsError) AiResultText.Foreground = (Brush)FindResource("NotesPaperWarningText");
                break;
        }

        if (!canEdit && edit) note = strings.ReadOnly;
        SetAiNote(note);
        OpenAiFlyout(ToolbarFlyout.AiResult);
        UpdateAiActionStates();
        if (hadKeyboard)
        {
            IsKeyboardMode = true;
            FocusAi(PrimaryResultAction());
        }
    }

    // Where Enter lands when a result arrives with the keyboard in the toolbar: Replace for an
    // edit (what the user asked for), Try again for a failure; an answer is only read, so
    // Enter there closes it and never changes the note.
    private IInputElement PrimaryResultAction() => _aiOutcome switch
    {
        NoteAiOutcome.Edit or NoteAiOutcome.Formulas when AiReplaceButton.IsEnabled => AiReplaceButton,
        NoteAiOutcome.Notice when AiRetryButton.Visibility == Visibility.Visible => AiRetryButton,
        _ => AiCloseButton,
    };

    private void SetResultText(string text, bool? rightToLeft)
    {
        AiResultText.Inlines.Clear();
        AiResultText.Inlines.Add(new Run(text));
        ApplyDirection(AiResultText, rightToLeft ?? TextDirectionResolver.Resolve(text).Direction == TextDirection.RightToLeft);
    }

    // The replacement as it will read in the note: prose, and its formulas drawn.
    private void ShowPreview(IReadOnlyList<InlineMathSpan> spans)
    {
        foreach (var span in spans)
        {
            if (span is InlineFormulaSpan formula)
                AiResultText.Inlines.Add(new InlineUIContainer(new InlineFormulaElement(formula.Latex, formula.Input, PreviewFontSize))
                    { BaselineAlignment = BaselineAlignment.Baseline });
            else
                AiResultText.Inlines.Add(new Run(((InlineTextSpan)span).Text));
        }

        var prose = string.Concat(spans.OfType<InlineTextSpan>().Select(span => span.Text));
        ApplyDirection(AiResultText, TextDirectionResolver.Resolve(prose).Direction == TextDirection.RightToLeft);
    }

    private static void ApplyDirection(TextBlock block, bool rightToLeft)
    {
        block.FlowDirection = rightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        block.TextAlignment = TextAlignment.Left; // the leading edge of its own direction
    }

    private void ShowFormulaChoices(NoteAiOutcome.Formulas formulas)
    {
        var several = formulas.Alternatives.Count > 1;
        var choices = new List<NoteFormattingToolbarButton>();
        for (var index = 0; index < formulas.Alternatives.Count; index++)
        {
            var formula = formulas.Alternatives[index];
            var element = new InlineFormulaElement(formula.Latex, formula.Input, PreviewFontSize + 1);
            var choice = new NoteFormattingToolbarButton
            {
                Style = (Style)FindResource("ToolbarButtonStyle"),
                Height = double.NaN,
                MinHeight = 30,
                Margin = new Thickness(0, 1, 0, 1),
                Padding = new Thickness(6, 4, 6, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                FlowDirection = FlowDirection.LeftToRight,
                // A wide formula is shown whole, smaller: never cut.
                Content = new Viewbox { Child = element, StretchDirection = StretchDirection.DownOnly, MaxHeight = 64 },
                Tag = index,
                IsHitTestVisible = several,
                State = several && index == 0 ? FormattingButtonState.On : FormattingButtonState.Off,
            };
            if (!several) choice.Focusable = false;
            AutomationProperties.SetName(choice, "Formula: " + formula.Latex);
            choice.Click += (sender, _) => ChooseFormula((int)((FrameworkElement)sender).Tag);
            choices.Add(choice);
        }

        AiFormulaChoices.ItemsSource = choices;
        AiFormulaChoices.Visibility = Visibility.Visible;
    }

    /// <summary>Picks one of several formula readings (the one Replace and Insert below will use).</summary>
    internal void ChooseFormula(int index)
    {
        if (_aiOutcome is not NoteAiOutcome.Formulas formulas || index < 0 || index >= formulas.Alternatives.Count) return;
        _aiChosenFormula = index;
        if (AiFormulaChoices.ItemsSource is not IEnumerable<NoteFormattingToolbarButton> choices) return;
        foreach (var choice in choices)
            choice.State = (int)choice.Tag == index && formulas.Alternatives.Count > 1 ? FormattingButtonState.On : FormattingButtonState.Off;
    }

    private void SetAiNote(string? note)
    {
        AiResultNote.Text = note ?? string.Empty;
        AiResultNote.Visibility = Shown(!string.IsNullOrEmpty(note));
        if (OpenFlyout != ToolbarFlyout.AiResult) return;
        MeasureAiFlyout();
        _flyoutHeight = Flyout.DesiredSize.Height;
        UpdatePlacement();
    }

    private void OpenAiFlyout(ToolbarFlyout flyout)
    {
        OpenFlyout = flyout;
        LinkPanel.Visibility = SizePanel.Visibility = FontPanel.Visibility = AlignOptions.Visibility = Visibility.Collapsed;
        AiMoreOptions.Visibility = Shown(flyout == ToolbarFlyout.AiMore);
        AiResultPanel.Visibility = Shown(flyout == ToolbarFlyout.AiResult);
        Flyout.Visibility = Visibility.Visible;
        // The surface is as wide as the page allows, up to its own width.
        var view = Viewport();
        AiResultPanel.Width = Math.Max(140, Math.Min(ResultWidth, view.Width - 2 * FormattingToolbarPlacement.EdgeMargin - 14));
        // No height limit left over from the previous content while this content is laid out.
        _listHeight = 0;
        AiResultScroll.MaxHeight = ResultListHeight;
        MeasureAiFlyout();
        _flyoutHeight = Flyout.DesiredSize.Height;
        _listHeight = flyout == ToolbarFlyout.AiResult ? AiResultScroll.DesiredSize.Height : 0;
        UpdateAiActionStates();
        UpdatePlacement();
    }

    // The surface's content changed deep inside it (text, formulas, a note): layout runs now, so its
    // size is the new content's (measuring the surface alone would return its previous size).
    private void MeasureAiFlyout()
    {
        Flyout.UpdateLayout();
        Flyout.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
    }

    /// <summary>Where an AI flyout lines up: the "more" list under its button, the result with the strip's leading edge.</summary>
    private double AiFlyoutAnchor(Rect strip, double width)
    {
        if (OpenFlyout == ToolbarFlyout.AiMore && AiMoreButton.IsVisible)
            return strip.Left + AiMoreButton.TranslatePoint(new Point(), Strip).X - (Strings.IsRightToLeft ? width - AiMoreButton.ActualWidth : 0);
        return Strings.IsRightToLeft ? strip.Right - width : strip.Left;
    }

    private void OnAiFlyoutClosed(ToolbarFlyout closed)
    {
        if (closed == ToolbarFlyout.AiResult)
        {
            _aiOutcome = null;
            AiResultText.Inlines.Clear();
            AiFormulaChoices.ItemsSource = null;
        }

        UpdateAiActionStates();
    }

    private void AiCloseButton_OnClick(object sender, RoutedEventArgs e) => CloseAiResult(refocus: true);

    /// <summary>Closes the result (nothing is applied); the strip stays in its AI mode.</summary>
    internal void CloseAiResult(bool refocus)
    {
        if (OpenFlyout != ToolbarFlyout.AiResult) return;
        if (refocus && Flyout.IsKeyboardFocusWithin)
        {
            if (Mode == ToolbarMode.AiCustom) FocusAi(AiInstruction);
            else VisibleOrMore(ButtonFor(_aiAction)).Focus();
        }

        CloseFlyout(refocus: false);
    }

    private void AiRetryButton_OnClick(object sender, RoutedEventArgs e) => RetryAi();

    // Shown only for a failure Settings can fix; its tooltip and name say where it goes.
    private void DescribeAiSettings(NoteAiOutcome.Notice? notice)
    {
        var place = notice is null ? null : Assistant?.SettingsFor(notice);
        AiSettingsButton.Visibility = Shown(place is not null);
        AiSettingsButton.ToolTip = place;
        AutomationProperties.SetName(AiSettingsButton, place ?? Strings.Settings);
    }

    private void AiSettingsButton_OnClick(object sender, RoutedEventArgs e) => OpenAiSettings();

    /// <summary>
    /// Opens Settings at the setting behind the failure shown (the same route as every Settings
    /// link: Notes is saved and left first). The AI strip closes; the note, its selection and
    /// its text stay as they are. Nothing in Settings is pressed or changed.
    /// </summary>
    internal bool OpenAiSettings()
    {
        if (_aiOutcome is not NoteAiOutcome.Notice { IsError: true, Cause: { } cause }
            || Assistant?.SettingsRoute is not { } route
            || Assistant.SettingsFor((NoteAiOutcome.Notice)_aiOutcome) is null) return false;
        ExitAi(refocus: false);
        return route.Open(cause);
    }

    internal bool RetryAi()
    {
        if (_aiOutcome is not NoteAiOutcome.Notice { IsError: true }) return false;
        return StartAiRequest(_aiAction, _aiInstruction, _aiTargetLanguage);
    }

    private void AiReplaceButton_OnClick(object sender, RoutedEventArgs e) => ApplyAiResult(replace: true);

    private void AiInsertButton_OnClick(object sender, RoutedEventArgs e) => ApplyAiResult(replace: false);

    /// <summary>
    /// Replace: the result takes the selection's place. Insert below: the selection stays and
    /// the result goes on a new line under it. Either is one undo step, applied once, and only
    /// while the block still holds the text the request was made for.
    /// </summary>
    internal bool ApplyAiResult(bool replace)
    {
        if (_ai is not { } session || _aiApplied) return false;
        IReadOnlyList<InlineMathSpan>? spans = _aiOutcome switch
        {
            NoteAiOutcome.Edit edit => edit.Spans,
            NoteAiOutcome.Formulas formulas => [formulas.Alternatives[Math.Clamp(_aiChosenFormula, 0, formulas.Alternatives.Count - 1)]],
            NoteAiOutcome.Answer answer when !replace => [new InlineTextSpan(answer.Text)], // an answer never replaces the text it is about
            _ => null,
        };
        if (spans is null) return false;
        var strings = Strings;
        var editor = session.Editor;
        if (!session.IsCurrent)
        {
            AiReplaceButton.IsEnabled = AiInsertButton.IsEnabled = false;
            SetAiNote(strings.TextChanged);
            return false;
        }

        if (editor.IsReadOnly || !editor.CanFormat)
        {
            AiReplaceButton.IsEnabled = AiInsertButton.IsEnabled = false;
            SetAiNote(strings.ReadOnly);
            return false;
        }

        _aiApplied = true;
        // Back in the text first: the change is the editor's own, with the caret after it.
        editor.TakeKeyboardBackFromInspector();
        var applied = replace
            ? editor.ReplaceRange(session.Start, session.Length, spans)
            : editor.InsertBelow(session.Start, session.Length, spans);
        ResetAi();
        RequestRefresh();
        return applied;
    }

    private void AiCopyButton_OnClick(object sender, RoutedEventArgs e) => CopyAiAnswer();

    internal bool CopyAiAnswer()
    {
        if (_aiOutcome is not NoteAiOutcome.Answer answer || !CopyText(answer.Text)) return false;
        SetAiNote(Strings.Copied);
        return true;
    }

    private async void AiQuickChatButton_OnClick(object sender, RoutedEventArgs e) => await OpenAiAnswerInQuickChatAsync();

    /// <summary>Continues in Quick Chat with the answer shown (no second request).</summary>
    internal async Task<bool> OpenAiAnswerInQuickChatAsync()
    {
        if (_aiOutcome is not NoteAiOutcome.Answer answer || _ai is not { } session || Assistant is not { } assistant) return false;
        var question = _aiInstruction ?? assistant.Strings.Label(_aiAction);
        AiQuickChatButton.IsEnabled = false;
        bool opened;
        try
        {
            opened = await assistant.OpenInQuickChatAsync(question, session.Portable, answer.Text);
        }
        finally
        {
            AiQuickChatButton.IsEnabled = true;
        }

        if (!ReferenceEquals(_ai, session) || !ReferenceEquals(_aiOutcome, answer)) return opened;
        if (opened) ExitAi(refocus: true);
        else SetAiNote(assistant.Strings.QuickChatBusy);
        return opened;
    }

    // ------------------------------------------------------------------ keys

    /// <summary>
    /// Esc, from the toolbar or from the text: one step back out of AI (close the result, cancel
    /// the request, leave the instruction, leave AI). False in the formatting state.
    /// </summary>
    internal bool HandleAiEscape()
    {
        if (OpenFlyout == ToolbarFlyout.AiResult)
        {
            CloseAiResult(refocus: true);
            return true;
        }

        if (OpenFlyout == ToolbarFlyout.AiMore)
        {
            CloseFlyout(refocus: true);
            return true;
        }

        if (Mode == ToolbarMode.Formatting) return false;
        AiBack();
        return true;
    }

    private static bool CopyToClipboard(string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 5)
            {
                Thread.Sleep(20);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return false;
            }
        }
    }
}
