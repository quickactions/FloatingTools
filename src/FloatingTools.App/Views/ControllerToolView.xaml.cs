using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// The Controller tool's view. It holds no state of its own: the conversation, draft and running
/// instruction live in the app-owned <see cref="ControllerToolViewModel"/>, so the view can be
/// created lazily on first show and kept across tool switches.
/// </summary>
public partial class ControllerToolView : UserControl
{
    /// <summary>An approval answered sooner than this after it appeared is refused (a stray or scripted click).</summary>
    internal static readonly TimeSpan ApprovalArmDelay = TimeSpan.FromMilliseconds(400);

    private ControllerToolViewModel? _viewModel;

    // The approval button the owner last pressed with the mouse or keyboard, and when.
    private Button? _pressedApprovalButton;
    private DateTimeOffset _pressedAt;

    public ControllerToolView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Subscribe(DataContext as ControllerToolViewModel);
        IsVisibleChanged += OnIsVisibleChanged;
        // Every button here hides or is disabled once used (Send becomes Stop, Retry waits, Undo and a
        // clarification's choices are spent); the composer takes focus back, so focus is never left on
        // the conversation list or the tool's frame.
        AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(OnActionClick));
    }

    internal TextBox Composer => ComposerTextBox;

    // A dock move hides and re-shows the panel: the conversation and the keyboard stay where they were.
    private bool _isDockTransition;
    internal void BeginDockTransition() => _isDockTransition = true;
    internal void EndDockTransition() => _isDockTransition = false;

    private void Subscribe(ControllerToolViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel)) return;
        if (_viewModel is not null)
        {
            _viewModel.Entries.CollectionChanged -= OnEntriesChanged;
            _viewModel.ApprovalShown -= OnApprovalShown;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.Entries.CollectionChanged += OnEntriesChanged;
            _viewModel.ApprovalShown += OnApprovalShown;
        }
    }

    private async void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_isDockTransition || e.NewValue is not true || _viewModel is null) return;
        ScrollToLatest();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsVisible && !_viewModel.IsWorking) ComposerTextBox.Focus();
        });
        // Asks AI Menu whether it is there (asynchronously; never starts it).
        await _viewModel.ActivateAsync();
    }

    private void OnActionClick(object sender, RoutedEventArgs e) =>
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsVisible) ComposerTextBox.Focus();
        });

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add) ScrollToLatest();
    }

    private void ScrollToLatest() =>
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ConversationScrollViewer.ScrollToEnd());

    private void ComposerTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Enter sends; Shift+Enter is a new line (the shortcut guide lists both).
        if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) return;
        GroupedTextHistory.CloseGroup(ComposerTextBox);
        e.Handled = true;
        if (_viewModel?.SubmitCommand.CanExecute(null) == true) _viewModel.SubmitCommand.Execute(null);
    }
    private void OnApprovalShown(object? sender, ControllerEntry entry) => ScrollToLatest();

    // ------------------------------------------------------------------ approvals

    // An approval counts only after a press on that very button (mouse or Space/Enter), once the
    // approval had been on screen for a moment. A bare Click raised by code or by UI Automation's
    // Invoke has no press before it, so it is refused; the request then waits for an answer or expires.
    // This guards against accidental activation and bare Invoke. It does not prove that the input came
    // from a person: synthesized input (SendInput, or events raised in this process) passes it.
    private void ApprovalButton_OnPreviewPress(object sender, MouseButtonEventArgs e) => NotePress(sender);

    private void ApprovalButton_OnPreviewKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Space or Key.Enter && !e.IsRepeat) NotePress(sender);
    }

    private void NotePress(object sender)
    {
        _pressedApprovalButton = sender as Button;
        _pressedAt = DateTimeOffset.UtcNow;
    }

    private void ApprovalButton_OnClick(object sender, RoutedEventArgs e)
    {
        var button = sender as Button;
        var pressed = button is not null && ReferenceEquals(_pressedApprovalButton, button)
                      && DateTimeOffset.UtcNow - _pressedAt < TimeSpan.FromSeconds(2);
        _pressedApprovalButton = null;
        if (!pressed || button?.DataContext is not ControllerEntry entry || button.Tag is not ControllerApprovalAnswer answer) return;
        if (_pressedAt - entry.ShownAt < ApprovalArmDelay) return;
        _viewModel?.AnswerApproval(entry, answer);
    }

    // ------------------------------------------------------------------ selecting and copying

    private void EntrySelect_OnClick(object sender, RoutedEventArgs e) => _viewModel?.SelectionChanged();

    // The shared "Add to Notes" choices for the selected messages, under the button.
    private void AddSelectedToNotesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedNotesDestination is { } source && _viewModel.SelectedCount > 0 && sender is FrameworkElement button)
            SharedUi.Controls.NotesDestinationMenu.Open(button, source);
    }

    // Keyboard copying in the conversation (never in the composer, which keeps its own editing keys):
    // Ctrl+A chooses every message unless a message's text has focus (then it selects that text);
    // Ctrl+C copies the chosen messages when no text is selected; Esc stops choosing.
    private void ConversationArea_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;
        var control = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
                      && (Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) == 0;
        // A message's own text (plain, or an answer's formatted text) keeps its text keys.
        var textBox = e.OriginalSource as System.Windows.Controls.Primitives.TextBoxBase;
        if (control && e.Key == Key.A && textBox is null)
        {
            _viewModel.SelectAllCommand.Execute(null);
            e.Handled = true;
        }
        else if (control && e.Key == Key.C && _viewModel.IsSelecting && _viewModel.SelectedCount > 0
                 && (textBox is null || HasNoSelection(textBox)))
        {
            _viewModel.CopySelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.IsSelecting)
        {
            _viewModel.StopSelectingCommand.Execute(null);
            e.Handled = true;
        }
    }

    private static bool HasNoSelection(System.Windows.Controls.Primitives.TextBoxBase text) => text switch
    {
        TextBox box => box.SelectionLength == 0,
        RichTextBox rich => rich.Selection.IsEmpty,
        _ => true,
    };
}
