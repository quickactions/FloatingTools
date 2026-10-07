using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Controls;

/// <summary>Connects one note-body TextBox to its grouped text history.</summary>
internal sealed class NoteTextUndoController
{
    private readonly NoteDirectionalTextBox _editor;
    private readonly NoteTextUndoHistory _history;
    private readonly DispatcherTimer _pauseTimer;
    private readonly CommandBinding _undoBinding;
    private readonly CommandBinding _redoBinding;
    private NoteTextEditKind? _pendingEdit;
    private bool _pendingEditRecorded;
    private NoteTextSelection _beforeEdit;
    private bool _applying;
    private long _inputGeneration;

    internal NoteTextUndoController(NoteDirectionalTextBox editor)
    {
        _editor = editor;
        _history = new NoteTextUndoHistory(editor.Text);
        _pauseTimer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(NoteTextUndoHistory.PauseMilliseconds)
        };
        _pauseTimer.Tick += OnPauseElapsed;
        editor.IsUndoEnabled = false;
        editor.PreviewKeyDown += OnPreviewKeyDown;
        editor.PreviewTextInput += OnPreviewTextInput;
        CommandManager.AddPreviewExecutedHandler(editor, OnPreviewCommandExecuted);
        editor.TextChanged += OnTextChanged;
        editor.SelectionChanged += OnSelectionChanged;
        editor.LostKeyboardFocus += OnLostKeyboardFocus;
        editor.Unloaded += OnUnloaded;
        editor.Loaded += OnLoaded;
        editor.DataContextChanged += OnDataContextChanged;
        TextCompositionManager.AddPreviewTextInputStartHandler(editor, OnCompositionStarted);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(editor, OnCompositionUpdated);
        TextCompositionManager.AddTextInputHandler(editor, OnCompositionCompleted);
        _undoBinding = new CommandBinding(ApplicationCommands.Undo,
            (_, e) => { Undo(); e.Handled = true; },
            (_, e) => { e.CanExecute = _history.CanUndo; e.Handled = true; });
        _redoBinding = new CommandBinding(ApplicationCommands.Redo,
            (_, e) => { Redo(); e.Handled = true; },
            (_, e) => { e.CanExecute = _history.CanRedo; e.Handled = true; });
        editor.CommandBindings.Add(_undoBinding);
        editor.CommandBindings.Add(_redoBinding);
    }

    internal bool CanUndo => _history.CanUndo;
    internal bool CanRedo => _history.CanRedo;
    internal bool IsPauseTimerRunning => _pauseTimer.IsEnabled;
    internal void PrepareEdit(NoteTextEditKind kind) => MarkEdit(kind);

    internal void Dispose()
    {
        _pauseTimer.Stop();
        _pauseTimer.Tick -= OnPauseElapsed;
        _editor.PreviewKeyDown -= OnPreviewKeyDown;
        _editor.PreviewTextInput -= OnPreviewTextInput;
        CommandManager.RemovePreviewExecutedHandler(_editor, OnPreviewCommandExecuted);
        _editor.TextChanged -= OnTextChanged;
        _editor.SelectionChanged -= OnSelectionChanged;
        _editor.LostKeyboardFocus -= OnLostKeyboardFocus;
        _editor.Unloaded -= OnUnloaded;
        _editor.Loaded -= OnLoaded;
        _editor.DataContextChanged -= OnDataContextChanged;
        TextCompositionManager.RemovePreviewTextInputStartHandler(_editor, OnCompositionStarted);
        TextCompositionManager.RemovePreviewTextInputUpdateHandler(_editor, OnCompositionUpdated);
        TextCompositionManager.RemoveTextInputHandler(_editor, OnCompositionCompleted);
        _editor.CommandBindings.Remove(_undoBinding);
        _editor.CommandBindings.Remove(_redoBinding);
    }

    internal bool HandleShortcut(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Z && modifiers == ModifierKeys.Control)
        {
            Undo();
            return true;
        }
        if ((key == Key.Y && modifiers == ModifierKeys.Control)
            || (key == Key.Z && modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            Redo();
            return true;
        }
        return false;
    }

    internal bool Undo()
    {
        CloseGroup();
        if (!_history.TryUndo(out var state)) return false;
        Apply(state);
        return true;
    }

    internal bool Redo()
    {
        CloseGroup();
        if (!_history.TryRedo(out var state)) return false;
        Apply(state);
        return true;
    }

    private void Apply(NoteTextHistoryState state)
    {
        _applying = true;
        _pendingEdit = null;
        _pendingEditRecorded = false;
        _inputGeneration++;
        try
        {
            // SetCurrentValue retains the TwoWay Text binding. Native undo is
            // disabled for this editor, so the controller owns the full history.
            _editor.SetCurrentValue(TextBox.TextProperty, state.Text);
            _editor.Select(Math.Clamp(state.Selection.Start, 0, _editor.Text.Length),
                Math.Clamp(state.Selection.Length, 0,
                    _editor.Text.Length - Math.Clamp(state.Selection.Start, 0, _editor.Text.Length)));
        }
        finally
        {
            _applying = false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (HandleShortcut(e.Key, modifiers))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back && modifiers == ModifierKeys.None)
            MarkEdit(NoteTextEditKind.Backspace);
        else if (e.Key == Key.Delete && modifiers == ModifierKeys.None)
            MarkEdit(NoteTextEditKind.Delete);
        else if (e.Key == Key.Enter && modifiers == ModifierKeys.None)
            MarkEdit(NoteTextEditKind.Enter);
        else if (e.Key == Key.V && modifiers == ModifierKeys.Control)
            MarkEdit(NoteTextEditKind.Paste);
        else if (e.Key == Key.X && modifiers == ModifierKeys.Control)
            MarkEdit(NoteTextEditKind.Cut);
        else if (IsNavigation(e.Key, modifiers))
            CloseGroup();
        else if (modifiers is ModifierKeys.None or ModifierKeys.Shift
                 && IsTextKey(e.Key))
            MarkEdit(NoteTextEditKind.Typing);
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e) =>
        MarkEdit(e.Text.Contains('\r') || e.Text.Contains('\n')
            ? NoteTextEditKind.Enter : NoteTextEditKind.Typing);

    private void OnPreviewCommandExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste)
            MarkEdit(NoteTextEditKind.Paste);
        else if (e.Command == ApplicationCommands.Cut)
            MarkEdit(NoteTextEditKind.Cut);
    }

    private void OnCompositionStarted(object sender, TextCompositionEventArgs e)
    {
        _history.BeginComposition();
        _pauseTimer.Stop();
        MarkEdit(NoteTextEditKind.Typing);
    }

    private void OnCompositionUpdated(object sender, TextCompositionEventArgs e)
    {
        _history.BeginComposition();
        _pauseTimer.Stop();
        MarkEdit(NoteTextEditKind.Typing);
    }

    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        _history.EndComposition();
        RestartPauseTimer();
    }

    private void MarkEdit(NoteTextEditKind kind)
    {
        if (_pendingEdit is null || _pendingEditRecorded)
        {
            _beforeEdit = CurrentSelection();
            _pendingEditRecorded = false;
        }
        _pendingEdit = kind;
        var generation = ++_inputGeneration;
        _editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (generation == _inputGeneration)
            {
                _pendingEdit = null;
                _pendingEditRecorded = false;
            }
        });
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_applying || _editor.Text == _history.CurrentText) return;
        if (_pendingEdit is not { } kind)
        {
            // Binding refresh, normalization, or another external writer: do
            // not replay an old edit onto content the controller did not own.
            _history.Reset(_editor.Text);
            _pauseTimer.Stop();
            _pendingEditRecorded = false;
            return;
        }

        _history.RecordChange(_editor.Text, _beforeEdit, CurrentSelection(),
            kind, Environment.TickCount64);
        _pendingEditRecorded = true;
        RestartPauseTimer();
    }

    private void OnSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_applying) return;
        if (_pendingEdit is not null)
        {
            if (_pendingEditRecorded) _history.UpdateAfterSelection(CurrentSelection());
        }
        else CloseGroup();
    }

    private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CloseGroup();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CloseGroup();
        _pendingEdit = null;
        _pendingEditRecorded = false;
        _inputGeneration++;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_editor.Text != _history.CurrentText) _history.Reset(_editor.Text);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // A reused editor can move to another block whose text happens to be
        // identical. TextChanged alone cannot identify that ownership change.
        _pauseTimer.Stop();
        _pendingEdit = null;
        _pendingEditRecorded = false;
        _inputGeneration++;
        _history.Reset(_editor.Text);
    }

    private void OnPauseElapsed(object? sender, EventArgs e)
    {
        _pauseTimer.Stop();
        _history.CloseAfterPause(Environment.TickCount64);
        if (_history.HasOpenGroup && !_history.IsComposing)
            RestartPauseTimer();
    }

    private void RestartPauseTimer()
    {
        _pauseTimer.Stop();
        if (_history.HasOpenGroup && !_history.IsComposing)
        {
            _pauseTimer.Interval = TimeSpan.FromMilliseconds(
                _history.MillisecondsUntilPause(Environment.TickCount64));
            _pauseTimer.Start();
        }
    }

    private void CloseGroup()
    {
        _pauseTimer.Stop();
        _history.CloseGroup();
    }

    private NoteTextSelection CurrentSelection() =>
        new(_editor.SelectionStart, _editor.SelectionLength);

    private static bool IsNavigation(Key key, ModifierKeys modifiers) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End
            or Key.PageUp or Key.PageDown
        || (key == Key.A && modifiers == ModifierKeys.Control);

    private static bool IsTextKey(Key key) =>
        key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9
            or >= Key.NumPad0 and <= Key.NumPad9 or Key.Space
            or >= Key.Oem1 and <= Key.Oem102;
}
