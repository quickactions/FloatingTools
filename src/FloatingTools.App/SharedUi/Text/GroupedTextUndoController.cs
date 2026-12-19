using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
namespace FloatingTools.App.SharedUi.Text;

/// <summary>
/// What the grouped history controller edits: a TextBox directly, or an editor whose
/// history text is its saved form (the Notes rich text editor).
/// </summary>
internal interface IGroupedTextTarget
{
    TextBoxBase Editor { get; }

    /// <summary>The text the history records; for a TextBox, its Text.</summary>
    string HistoryText { get; }

    GroupedTextSelection Selection { get; }

    /// <summary>Restores a recorded state (text and selection).</summary>
    void Apply(GroupedTextHistoryState state);

    /// <summary>
    /// A TextBox can change from bindings and other writers, so an edit the controller
    /// did not see begin resets its history. An editor whose every change comes from its
    /// own input records such a change as one step instead.
    /// </summary>
    bool OwnsAllChanges { get; }
}

internal sealed class TextBoxGroupedTextTarget(TextBox editor) : IGroupedTextTarget
{
    public TextBoxBase Editor => editor;
    public string HistoryText => editor.Text;
    public GroupedTextSelection Selection => new(editor.SelectionStart, editor.SelectionLength);
    public bool OwnsAllChanges => false;

    public void Apply(GroupedTextHistoryState state)
    {
        // SetCurrentValue retains the TwoWay Text binding. Native undo is
        // disabled for this editor, so the controller owns the full history.
        editor.SetCurrentValue(TextBox.TextProperty, state.Text);
        editor.Select(Math.Clamp(state.Selection.Start, 0, editor.Text.Length),
            Math.Clamp(state.Selection.Length, 0,
                editor.Text.Length - Math.Clamp(state.Selection.Start, 0, editor.Text.Length)));
    }
}

/// <summary>Connects one editable text editor to its grouped text history.</summary>
internal sealed class GroupedTextUndoController
{
    private readonly IGroupedTextTarget _target;
    private readonly TextBoxBase _editor;
    private readonly GroupedTextUndoHistory _history;
    private readonly DispatcherTimer _pauseTimer;
    private readonly CommandBinding _undoBinding;
    private readonly CommandBinding _redoBinding;
    private GroupedTextEditKind? _pendingEdit;
    private bool _pendingEditRecorded;
    private GroupedTextSelection _beforeEdit;
    private bool _applying;
    private long _inputGeneration;
    private bool? _externalIntent;
    private GroupedTextSelection _externalBefore;
    private readonly bool _previousNativeUndoSetting;

    /// <summary>The time edits are stamped with (tests hold it still so a slow machine adds no pause).</summary>
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal GroupedTextUndoController(TextBox editor)
        : this(new TextBoxGroupedTextTarget(editor))
    {
    }

    internal GroupedTextUndoController(IGroupedTextTarget target)
    {
        _target = target;
        var editor = target.Editor;
        _editor = editor;
        _history = new GroupedTextUndoHistory(target.HistoryText);
        _previousNativeUndoSetting = editor.IsUndoEnabled;
        _pauseTimer = new DispatcherTimer(DispatcherPriority.Background, editor.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(GroupedTextUndoHistory.PauseMilliseconds)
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
        // A RichTextBox marks TextInput handled, so its composition end needs handled events too.
        if (target.OwnsAllChanges)
            editor.AddHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler(OnCompositionCompleted), true);
        else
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
    internal void PrepareEdit(GroupedTextEditKind kind) => MarkEdit(kind);

    internal void PrepareExternalChange(bool recordAsGroup)
    {
        CloseGroup();
        _externalBefore = CurrentSelection();
        _pendingEdit = null;
        _pendingEditRecorded = false;
        _externalIntent = recordAsGroup;
        var generation = ++_inputGeneration;
        _editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (generation == _inputGeneration) _externalIntent = null;
        });
    }

    internal void Reset()
    {
        _pauseTimer.Stop();
        _pendingEdit = null;
        _pendingEditRecorded = false;
        _externalIntent = null;
        _inputGeneration++;
        _history.Reset(_target.HistoryText);
    }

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
        if (_target.OwnsAllChanges)
            _editor.RemoveHandler(TextCompositionManager.TextInputEvent, new TextCompositionEventHandler(OnCompositionCompleted));
        else
            TextCompositionManager.RemoveTextInputHandler(_editor, OnCompositionCompleted);
        _editor.CommandBindings.Remove(_undoBinding);
        _editor.CommandBindings.Remove(_redoBinding);
        _editor.IsUndoEnabled = _previousNativeUndoSetting;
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

    private void Apply(GroupedTextHistoryState state)
    {
        _applying = true;
        _pendingEdit = null;
        _pendingEditRecorded = false;
        _inputGeneration++;
        try
        {
            _target.Apply(state);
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

        if (e.Key == Key.Back && modifiers is ModifierKeys.None or ModifierKeys.Control)
            MarkEdit(GroupedTextEditKind.Backspace);
        else if (e.Key == Key.Delete && modifiers is ModifierKeys.None or ModifierKeys.Control)
            MarkEdit(GroupedTextEditKind.Delete);
        else if (e.Key == Key.Enter)
        {
            CloseGroup();
            if ((modifiers == ModifierKeys.Shift && _editor.AcceptsReturn)
                || (modifiers == ModifierKeys.None
                    && GroupedTextHistory.ResolveEnterMode(_editor) == GroupedTextEnterMode.Newline))
                MarkEdit(GroupedTextEditKind.Enter);
        }
        else if (e.Key == Key.V && modifiers == ModifierKeys.Control)
            MarkEdit(GroupedTextEditKind.Paste);
        else if (e.Key == Key.X && modifiers == ModifierKeys.Control)
            MarkEdit(GroupedTextEditKind.Cut);
        else if (IsNavigation(e.Key, modifiers))
            CloseGroup();
        else if (modifiers is ModifierKeys.None or ModifierKeys.Shift
                 && IsTextKey(e.Key))
            MarkEdit(GroupedTextEditKind.Typing);
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Contains('\r') || e.Text.Contains('\n'))
        {
            if (GroupedTextHistory.ResolveEnterMode(_editor) == GroupedTextEnterMode.Newline
                || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                MarkEdit(GroupedTextEditKind.Enter);
            else CloseGroup();
        }
        else MarkEdit(GroupedTextEditKind.Typing);
    }

    private void OnPreviewCommandExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command == ApplicationCommands.Paste)
            MarkEdit(GroupedTextEditKind.Paste);
        else if (e.Command == ApplicationCommands.Cut)
            MarkEdit(GroupedTextEditKind.Cut);
    }

    private void OnCompositionStarted(object sender, TextCompositionEventArgs e)
    {
        _history.BeginComposition();
        _pauseTimer.Stop();
        MarkEdit(GroupedTextEditKind.Typing);
    }

    private void OnCompositionUpdated(object sender, TextCompositionEventArgs e)
    {
        _history.BeginComposition();
        _pauseTimer.Stop();
        MarkEdit(GroupedTextEditKind.Typing);
    }

    private void OnCompositionCompleted(object sender, TextCompositionEventArgs e)
    {
        _history.EndComposition();
        RestartPauseTimer();
    }

    private void MarkEdit(GroupedTextEditKind kind)
    {
        // A no-op external write may leave its intent pending until Background.
        // Fresh input always owns the next edit, even when it arrives first.
        _externalIntent = null;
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
        if (_applying || _target.HistoryText == _history.CurrentText) return;
        if (_externalIntent is { } recordExternal)
        {
            _externalIntent = null;
            if (recordExternal)
            {
                _history.RecordChange(_target.HistoryText, _externalBefore, CurrentSelection(),
                    GroupedTextEditKind.External, Clock());
                _pendingEdit = GroupedTextEditKind.External;
                _pendingEditRecorded = true;
            }
            else Reset();
            return;
        }
        var kind = _pendingEdit;
        if (kind is null && _target.OwnsAllChanges)
        {
            // A RichTextBox applies typed text after its input events, from its own
            // queue, so the marked edit may already have expired: it is still typing,
            // and the selection change that follows belongs to it too.
            kind = GroupedTextEditKind.Typing;
            _pendingEdit = kind;
            var generation = ++_inputGeneration;
            _editor.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (generation != _inputGeneration) return;
                _pendingEdit = null;
                _pendingEditRecorded = false;
            });
        }

        if (kind is null)
        {
            // Binding refresh, normalization, or another external writer: do
            // not replay an old edit onto content the controller did not own.
            Reset();
            return;
        }

        if (!_target.OwnsAllChanges && !GroupedTextEditPlausibility.Matches(_history.CurrentText, _target.HistoryText,
                _beforeEdit, kind.Value, _history.IsComposing))
        {
            Reset();
            return;
        }

        _history.RecordChange(_target.HistoryText, _beforeEdit, CurrentSelection(),
            kind.Value, Clock());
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
        if (_target.HistoryText != _history.CurrentText) Reset();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // A reused editor can move to another block whose text happens to be
        // identical. TextChanged alone cannot identify that ownership change.
        Reset();
    }

    private void OnPauseElapsed(object? sender, EventArgs e)
    {
        _pauseTimer.Stop();
        _history.CloseAfterPause(Clock());
        if (_history.HasOpenGroup && !_history.IsComposing)
            RestartPauseTimer();
    }

    private void RestartPauseTimer()
    {
        _pauseTimer.Stop();
        if (_history.HasOpenGroup && !_history.IsComposing)
        {
            _pauseTimer.Interval = TimeSpan.FromMilliseconds(
                _history.MillisecondsUntilPause(Clock()));
            _pauseTimer.Start();
        }
    }

    internal void CloseGroup()
    {
        _pauseTimer.Stop();
        _history.CloseGroup();
    }

    /// <summary>
    /// Records the target's current state as one closed step, unless it already is the
    /// recorded state. For a change the document may not report as a text change (formatting
    /// of a rich text editor's saved form); one it did report was recorded already.
    /// </summary>
    internal void RecordStep(GroupedTextSelection before)
    {
        if (_target.HistoryText == _history.CurrentText) return;
        CloseGroup();
        _history.RecordChange(_target.HistoryText, before, CurrentSelection(), GroupedTextEditKind.External, Clock());
    }

    private GroupedTextSelection CurrentSelection() =>
        _target.Selection;

    private static bool IsNavigation(Key key, ModifierKeys modifiers) =>
        key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End
            or Key.PageUp or Key.PageDown
        || (key == Key.A && modifiers == ModifierKeys.Control);

    private static bool IsTextKey(Key key) =>
        key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9
            or >= Key.NumPad0 and <= Key.NumPad9 or Key.Space
            or >= Key.Oem1 and <= Key.Oem102;
}
