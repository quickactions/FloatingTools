using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// The panel's application-wide keys and overlays: application shortcuts (from the registry),
/// Ctrl+Z / Ctrl+Y for the active tool's item history, the undo notice in the header, and the
/// shortcut guide.
///
/// Undo routing, in order:
/// 1. A text box that has typing to undo (or redo) keeps the key: its own text history.
/// 2. In Notes, while a note is shown, the note's document history (and its existing routing).
/// 3. Otherwise the active tool's item history (deleted notes, chats, translations, events);
///    on the Settings Tools page, the tool order. Another tool's history is never reached.
/// </summary>
public partial class PanelWindow
{
    private ApplicationHistory? _history;
    private UndoNoticeModel? _undoNotice;
    private ApplicationShortcutRouter? _shortcuts;
    private ShortcutGuidePanel? _guide;
    private IInputElement? _focusBeforeGuide;

    internal ApplicationHistory? History => _history;

    internal UndoNoticeModel? UndoNotice => _undoNotice;

    internal ShortcutGuidePanel? ShortcutGuide => _guide;

    internal bool IsShortcutGuideOpen => ShortcutGuideOverlay.Visibility == Visibility.Visible;

    /// <summary>Connects the shared history, its notice and the shortcut router (App does this once).</summary>
    internal void AttachNavigation(ApplicationHistory history, UndoNoticeModel notice, ApplicationShortcutRouter shortcuts)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _undoNotice = notice ?? throw new ArgumentNullException(nameof(notice));
        _shortcuts = shortcuts ?? throw new ArgumentNullException(nameof(shortcuts));
        _undoNotice.PropertyChanged += OnUndoNoticeChanged;
        if (DataContext is FloatingToolbarViewModel toolbar)
        {
            // A notice belongs to the tool it was shown in: switching tools puts it away.
            toolbar.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(FloatingToolbarViewModel.ActiveTool) or nameof(FloatingToolbarViewModel.PanelState))
                    _undoNotice.Dismiss();
            };
        }

        ApplyUndoNotice();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled) return;
        if (IsShortcutGuideOpen && ShortcutGesture.RealKey(e) == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            CloseShortcutGuide();
            e.Handled = true;
            return;
        }

        // Before App connects the shared registry (and in tests), the default keys still work.
        if (_shortcuts is null && DataContext is FloatingToolbarViewModel toolbar)
            _shortcuts = new ApplicationShortcutRouter(new ShortcutRegistry(), toolbar)
            {
                ShowGuide = ShowShortcutGuide,
                DismissGuide = TryDismissShortcutGuide
            };
        if (_shortcuts?.TryHandle(e) == true) return;
        HandleHistoryKey(e);
    }

    // ------------------------------------------------------------------ undo / redo

    internal void HandleHistoryKey(KeyEventArgs e)
    {
        // While Settings records a shortcut, every key belongs to the recorder.
        if (_history is null || e.Handled || ApplicationShortcutRouter.IsRecording) return;
        var key = ShortcutGesture.RealKey(e);
        var modifiers = Keyboard.Modifiers;
        var undo = key == Key.Z && modifiers == ModifierKeys.Control;
        var redo = key == Key.Y && modifiers == ModifierKeys.Control
            || key == Key.Z && modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        if (!undo && !redo) return;
        if (ActiveHistoryContext() is not { } context) return;
        if (EditorOwnsHistoryKey(key, modifiers, undo)) return;
        if (undo ? !_history.CanUndo(context) : !_history.CanRedo(context)) return;
        e.Handled = true; // claimed before the step awaits its save
        _ = undo ? _history.UndoAsync(context) : _history.RedoAsync(context);
    }

    /// <summary>The item history Ctrl+Z reaches now: the active tool's, or the tool order on the Settings Tools page.</summary>
    internal HistoryContext? ActiveHistoryContext()
    {
        if (DataContext is not FloatingToolbarViewModel toolbar || !IsVisible) return null;
        return toolbar.PanelState switch
        {
            // Only on the Tools page, where the order is shown: elsewhere in Settings Ctrl+Z never
            // reorders tools out of sight (a text box's own undo is untouched either way).
            PanelState.ApplicationSettings => _applicationSettingsViewModel.Navigation.ShownPage == SettingsPage.Tools
                ? HistoryContext.ToolOrder
                : null,
            PanelState.ActiveTool => toolbar.ActiveTool switch
            {
                ToolId.Notes => HistoryContext.Notes,
                ToolId.QuickChat => HistoryContext.QuickChat,
                ToolId.Translation => HistoryContext.Translation,
                ToolId.Calendar => HistoryContext.Calendar,
                // No item history of its own: its changes are undone through AI Menu's receipts
                // (the Undo on each answer), never through a competing history.
                ToolId.Controller => null,
                _ => null
            },
            _ => null
        };
    }

    private bool EditorOwnsHistoryKey(Key key, ModifierKeys modifiers, bool undo)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        var textBox = FindAncestor<TextBoxBase>(focused);
        var command = undo ? ApplicationCommands.Undo : ApplicationCommands.Redo;
        // Any text box (native history, grouped history, a note's editor) with something to undo.
        if (textBox is not null && command.CanExecute(null, textBox)) return true;

        // A shown note: the Notes view routes the key to its document history.
        if (DataContext is FloatingToolbarViewModel { PanelState: PanelState.ActiveTool, ActiveTool: ToolId.Notes }
            && ExistingNotesView is { } notes
            && !_notesToolViewModel.IsMenuOpen
            && !_notesToolViewModel.IsReaderPage)
        {
            return notes.ResolveHistoryShortcut(key, modifiers) is NotesHistoryAction.DocumentUndo or NotesHistoryAction.DocumentRedo;
        }

        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        for (var current = element; current is not null;
             current = current is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                 : LogicalTreeHelper.GetParent(current))
        {
            if (current is T match) return match;
        }

        return null;
    }

    // ------------------------------------------------------------------ the undo notice

    private void OnUndoNoticeChanged(object? sender, PropertyChangedEventArgs e) => ApplyUndoNotice();

    private void ApplyUndoNotice()
    {
        if (_undoNotice is null) return;
        var visible = _undoNotice.IsVisible;
        UndoNoticeHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // The title is covered, not removed: the header keeps its layout.
        ActivePanelTitleText.Visibility = visible ? Visibility.Hidden : Visibility.Visible;
        UndoNoticeText.Text = _undoNotice.Message;
        UndoNoticeText.ToolTip = _undoNotice.Message;
        UndoNoticeText.SetResourceReference(TextBlock.ForegroundProperty,
            _undoNotice.IsFailure ? "FloatingToolsBrushStatusError" : "FloatingToolsBrushForegroundPrimary");
        UndoNoticeUndoButton.Visibility = _undoNotice.CanUndo ? Visibility.Visible : Visibility.Collapsed;
        if (!visible && UndoNoticeHost.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    private async void UndoNoticeUndoButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_undoNotice is null) return;
        await _undoNotice.UndoAsync();
    }

    private void UndoNotice_OnHoldChanged(object sender, MouseEventArgs e) => UpdateNoticeHold();

    private void UndoNotice_OnKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateNoticeHold();

    private void UpdateNoticeHold() =>
        _undoNotice?.SetHeld(UndoNoticeHost.IsMouseOver || UndoNoticeHost.IsKeyboardFocusWithin);

    // ------------------------------------------------------------------ the shortcut guide

    /// <summary>Shows a page of Settings once Settings is shown and laid out (the Controller's page.open).</summary>
    internal void ShowSettingsSection(Services.Controller.ControllerPage page) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (ApplicationSettings.Content is ApplicationSettingsView view) view.ShowSection(page);
        });

    /// <summary>Shows the shortcut guide over the panel's content (F1). The panel opens first when it is closed.</summary>
    internal void ShowShortcutGuide()
    {
        if (_shortcuts is null) return;
        // Taken before the panel opens: the surface the guide was asked from.
        if (!IsShortcutGuideOpen) _focusBeforeGuide = Keyboard.FocusedElement;
        if (DataContext is FloatingToolbarViewModel { PanelState: not (PanelState.ActiveTool or PanelState.ApplicationSettings) } toolbar)
            toolbar.SelectToolCommand.Execute(toolbar.ActiveTool);
        if (_guide is null)
        {
            _guide = new ShortcutGuidePanel(_shortcuts.Registry) { MaxWidth = 520 };
            _guide.CloseRequested += (_, _) => CloseShortcutGuide();
            ShortcutGuideHost.Child = _guide;
        }

        // The guide opens in the app's language; its switch changes only the guide.
        _guide.GuideLanguage = _notesToolViewModel.ApplicationLanguage;
        _guide.SearchBox.Text = string.Empty;
        ShortcutGuideOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => _guide.SearchBox.Focus());
    }

    internal void CloseShortcutGuide()
    {
        if (!IsShortcutGuideOpen) return;
        var restore = _focusBeforeGuide;
        HideShortcutGuide();
        // Back to where the guide was asked from; when that is gone (or was only the panel
        // itself), to the input of what the guide covered.
        if (restore is UIElement { IsVisible: true } element && !ReferenceEquals(element, this)
            && !ReferenceEquals(element, VisiblePanelHost) && element.Focus())
            return;
        FocusPrimaryInput();
    }

    /// <summary>Puts the guide away without moving the keyboard (the caller says where it goes).</summary>
    internal void HideShortcutGuide()
    {
        if (!IsShortcutGuideOpen) return;
        ShortcutGuideOverlay.Visibility = Visibility.Collapsed;
        _focusBeforeGuide = null;
        if (ShortcutGuideOverlay.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    /// <summary>"Return" with the guide up: closes it and reports true.</summary>
    internal bool TryDismissShortcutGuide()
    {
        if (!IsShortcutGuideOpen || !IsVisible) return false;
        CloseShortcutGuide();
        return true;
    }

    private void ShortcutGuideScrim_OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A press outside the guide card closes it.
        if (ReferenceEquals(e.OriginalSource, sender))
        {
            CloseShortcutGuide();
            e.Handled = true;
        }
    }
}
