using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// N17 Find in note: Ctrl+F on the note page opens a find bar above the page. Matches of the
/// current note (<see cref="NoteTextSearch"/>, the PDF reader's matching) are drawn over the
/// text; Enter / Shift+Enter (and F3 / Shift+F3) go to the next and previous one, the bar says
/// "3 of 12", and Esc closes it with the caret at the match. The note is never changed by a
/// search; typing in it while the bar is open finds anew. "All notes" hands the query to the
/// existing notes-wide search. Ctrl+F while reading a PDF stays the reader's search.
/// </summary>
public partial class NotesToolView
{
    private IReadOnlyList<NoteTextMatch> _findMatches = [];
    private int _findActive = -1;
    private DispatcherTimer? _findRefresh;
    private NotesToolViewModel? _findOwner;
    private INotifyCollectionChanged? _findObservedCollection;
    private readonly List<TextNoteBlock> _findObservedBlocks = [];
    private WeakReference<NoteRichTextEditor>? _findReturn;

    /// <summary>The modifier keys held (tests stand in for Shift).</summary>
    internal static Func<ModifierKeys> FindModifiers { get; set; } = () => Keyboard.Modifiers;

    internal bool IsFindOpen => NoteFindBar.Visibility == Visibility.Visible;

    internal IReadOnlyList<NoteTextMatch> FindMatches => _findMatches;

    internal int FindActiveIndex => _findActive;

    internal string FindStatus => NoteFindStatus.Text;

    /// <summary>Ctrl+F on the note page: the find bar, with a selected word of the text as the query.</summary>
    internal void OpenFind()
    {
        if (DataContext is not NotesToolViewModel viewModel || viewModel.ActiveNote is null) return;
        var editor = FocusedNoteEditor();
        if (editor is not null) _findReturn = new WeakReference<NoteRichTextEditor>(editor);
        if (editor is { SelectionLength: > 0 and <= 120 } selecting
            && selecting.Text.Substring(selecting.SelectionStart, selecting.SelectionLength) is var selected
            && !selected.Contains('\n') && !selected.Contains('$'))
        {
            NoteFindTextBox.Text = selected;
        }

        if (!IsFindOpen)
        {
            NoteFindBar.Visibility = Visibility.Visible;
            Observe(viewModel);
        }

        RefreshFind(nearCaret: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            NoteFindTextBox.Focus();
            NoteFindTextBox.SelectAll();
        });
    }

    /// <summary>Closes the bar; the keyboard goes back to the text, at the active match.</summary>
    internal void CloseFind(bool returnFocus = true)
    {
        if (!IsFindOpen) return;
        var match = _findActive >= 0 && _findActive < _findMatches.Count ? _findMatches[_findActive] : null;
        NoteFindBar.Visibility = Visibility.Collapsed;
        StopObserving();
        foreach (var editor in NoteEditors()) editor.ClearSearchMatches();
        _findMatches = [];
        _findActive = -1;
        if (!returnFocus) return;
        if (match is not null && EditorFor(match.Block) is { } target)
        {
            target.Focus();
            target.Select(match.Start + match.Length, 0);
        }
        else if (_findReturn?.TryGetTarget(out var previous) == true && previous.IsVisible)
        {
            previous.Focus();
        }
    }

    internal void FindNext() => StepFind(+1);

    internal void FindPrevious() => StepFind(-1);

    private void StepFind(int step)
    {
        if (_findMatches.Count == 0) return;
        _findActive = (_findActive + step + _findMatches.Count) % _findMatches.Count;
        ShowFindMatches(bringIntoView: true);
    }

    // ------------------------------------------------------------------ finding

    private void RefreshFind(bool nearCaret = false)
    {
        if (DataContext is not NotesToolViewModel viewModel || !IsFindOpen) return;
        var previous = _findActive >= 0 && _findActive < _findMatches.Count ? _findMatches[_findActive] : null;
        _findMatches = NoteTextSearch.Find(viewModel.ActiveBlocks, NoteFindTextBox.Text);
        _findActive = _findMatches.Count == 0 ? -1 : ChooseActive(viewModel, previous, nearCaret);
        ShowFindMatches(bringIntoView: _findActive >= 0);
    }

    // The same match as before if it is still there; otherwise the first one at or after where
    // the user is (the match before, the caret), so finding never jumps back to the top.
    private int ChooseActive(NotesToolViewModel viewModel, NoteTextMatch? previous, bool nearCaret)
    {
        var blocks = NoteTextSearch.TextBlocks(viewModel.ActiveBlocks).ToList(); // table cells in reading order too
        (int Block, int Offset)? from = null;
        if (previous is not null && blocks.IndexOf(previous.Block) is >= 0 and var previousBlock) from = (previousBlock, previous.Start);
        else if (nearCaret && _findReturn?.TryGetTarget(out var editor) == true && editor.DataContext is TextNoteBlock block
                 && blocks.IndexOf(block) is >= 0 and var caretBlock) from = (caretBlock, editor.CaretIndex);
        if (from is not { } position) return 0;
        for (var index = 0; index < _findMatches.Count; index++)
        {
            var match = _findMatches[index];
            var block = blocks.IndexOf(match.Block);
            if (block > position.Block || block == position.Block && match.Start >= position.Offset) return index;
        }

        return 0;
    }

    private void ShowFindMatches(bool bringIntoView)
    {
        var count = _findMatches.Count;
        NoteFindStatus.Text = NoteFindTextBox.Text.Trim().Length == 0 ? string.Empty
            : count == 0 ? NotesTextSource.Instance.Text.NoMatches
            : string.Format(NotesTextSource.Instance.Text.FindCount, _findActive + 1, $"{count}{(count >= NoteTextSearch.MaximumMatches ? "+" : string.Empty)}");
        NoteFindPreviousButton.IsEnabled = NoteFindNextButton.IsEnabled = count > 0;
        var active = _findActive >= 0 && _findActive < count ? _findMatches[_findActive] : null;
        foreach (var editor in NoteEditors())
        {
            var mine = new List<(int Start, int Length)>();
            var activeHere = -1;
            for (var index = 0; index < count; index++)
            {
                if (!ReferenceEquals(_findMatches[index].Block, editor.DataContext)) continue;
                if (index == _findActive) activeHere = mine.Count;
                mine.Add((_findMatches[index].Start, _findMatches[index].Length));
            }

            editor.ShowSearchMatches(mine, activeHere);
        }

        if (bringIntoView && active is not null && EditorFor(active.Block) is { } target)
            target.BringRangeIntoView(active.Start, active.Length);
    }

    // ------------------------------------------------------------------ the note changes

    private void Observe(NotesToolViewModel viewModel)
    {
        StopObserving();
        _findOwner = viewModel;
        viewModel.PropertyChanged += FindOwner_OnPropertyChanged;
        _findObservedCollection = viewModel.ActiveBlocks;
        _findObservedCollection.CollectionChanged += FindBlocks_OnCollectionChanged;
        foreach (var block in NoteTextSearch.TextBlocks(viewModel.ActiveBlocks))
        {
            block.PropertyChanged += FindBlock_OnPropertyChanged;
            _findObservedBlocks.Add(block);
        }
    }

    private void StopObserving()
    {
        _findRefresh?.Stop();
        if (_findOwner is { } owner) owner.PropertyChanged -= FindOwner_OnPropertyChanged;
        if (_findObservedCollection is { } collection) collection.CollectionChanged -= FindBlocks_OnCollectionChanged;
        _findObservedCollection = null;

        foreach (var block in _findObservedBlocks) block.PropertyChanged -= FindBlock_OnPropertyChanged;
        _findObservedBlocks.Clear();
        _findOwner = null;
    }

    private void FindOwner_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not NotesToolViewModel viewModel) return;
        if (e.PropertyName is nameof(NotesToolViewModel.IsReaderPage) or nameof(NotesToolViewModel.IsSettingsPage)
            && (viewModel.IsReaderPage || viewModel.IsSettingsPage))
        {
            CloseFind(returnFocus: false); // the note is no longer what is shown
            return;
        }

        if (e.PropertyName != nameof(NotesToolViewModel.ActiveBlocks)) return;
        // Another note: find the same words in it, once its blocks are on screen.
        _findMatches = [];
        _findActive = -1;
        Observe(viewModel);
        ScheduleFindRefresh();
    }

    private void FindBlocks_OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_findOwner is { } owner) Observe(owner);
        ScheduleFindRefresh();
    }

    private void FindBlock_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TextNoteBlock.Text)) ScheduleFindRefresh();
    }

    private void ScheduleFindRefresh()
    {
        if (_findRefresh is null)
        {
            _findRefresh = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
            _findRefresh.Tick += (_, _) =>
            {
                _findRefresh.Stop();
                RefreshFind();
            };
        }

        _findRefresh.Stop();
        _findRefresh.Start();
    }

    /// <summary>Test seam: runs a pending refresh now.</summary>
    internal void FlushFindRefresh()
    {
        if (_findRefresh is not { IsEnabled: true } timer) return;
        timer.Stop();
        RefreshFind();
    }

    // ------------------------------------------------------------------ the bar

    private void NoteFindTextBox_OnTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsFindOpen) return;
        _findMatches = [];
        _findActive = -1;
        RefreshFind(nearCaret: true);
    }

    private void NoteFindTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = FindModifiers();
        var shift = modifiers == ModifierKeys.Shift;
        if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            CloseFind();
        }
        else if (e.Key is Key.Enter or Key.F3 && (modifiers == ModifierKeys.None || shift))
        {
            e.Handled = true;
            if (shift) FindPrevious();
            else FindNext();
        }
    }

    // F3 / Shift+F3 also while the keyboard is in the note.
    internal bool HandleFindKey(KeyEventArgs e)
    {
        var modifiers = FindModifiers();
        if (!IsFindOpen || e.Key != Key.F3 || modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        if (modifiers == ModifierKeys.Shift) FindPrevious();
        else FindNext();
        return true;
    }

    private void NoteFindPreviousButton_OnClick(object sender, RoutedEventArgs e) => FindPrevious();

    private void NoteFindNextButton_OnClick(object sender, RoutedEventArgs e) => FindNext();

    private void NoteFindCloseButton_OnClick(object sender, RoutedEventArgs e) => CloseFind();

    // The same words in every note: the overview's notes search, which already exists.
    private void NoteFindAllNotesButton_OnClick(object sender, RoutedEventArgs e) => SearchAllNotes();

    internal void SearchAllNotes()
    {
        var query = NoteFindTextBox.Text.Trim();
        CloseFind(returnFocus: false);
        if (DataContext is NotesToolViewModel viewModel) viewModel.SearchQuery = query;
        FocusNotesSearch();
    }

    // ------------------------------------------------------------------ editors

    private IEnumerable<NoteRichTextEditor> NoteEditors() => EditorsUnder(NoteBlocksItemsControl);

    private NoteRichTextEditor? EditorFor(TextNoteBlock block) =>
        NoteEditors().FirstOrDefault(editor => ReferenceEquals(editor.DataContext, block));

    private NoteRichTextEditor? FocusedNoteEditor() =>
        Keyboard.FocusedElement is DependencyObject focused
            ? NoteEditors().FirstOrDefault(editor => editor.IsKeyboardFocusWithin || ReferenceEquals(editor, focused))
            : null;

    private static IEnumerable<NoteRichTextEditor> EditorsUnder(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is NoteRichTextEditor editor)
            {
                yield return editor;
                continue;
            }

            foreach (var nested in EditorsUnder(child)) yield return nested;
        }
    }
}
