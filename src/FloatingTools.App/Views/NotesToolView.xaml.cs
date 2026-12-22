using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Popups;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

public partial class NotesToolView : UserControl
{
    public static readonly DependencyProperty IsTopDockedProperty =
        DependencyProperty.Register(nameof(IsTopDocked), typeof(bool), typeof(NotesToolView),
            new PropertyMetadata(false));

    public bool IsTopDocked
    {
        get => (bool)GetValue(IsTopDockedProperty);
        private set => SetValue(IsTopDockedProperty, value);
    }

    public void SetTopDocked(bool isTopDocked) => IsTopDocked = isTopDocked;

    private ImageResizeSession? _imageResizeSession;
    private ImageNoteBlock? _renamingImage;
    private int _imageToggleGeneration;
    private NotesToolViewModel? _imageMetadataOwner;
    private readonly NotesScrollPositionKeeper _scrollPosition;
    private bool _hasShownOnce;
    internal bool IsDockTransitionCaptured { get; private set; }
    internal bool HasPendingScrollRestore => _scrollPosition.IsPending;

    public FrameworkElement NotesContentSurfaceElement => NotesContentSurface;

    public AnchoredPopupHost NotesPopupHostElement => NotesPopupHost;

    /// <summary>The note page's one text selection (paragraphs and table cells).</summary>
    internal NotesSelectionOwnership SelectionOwnership { get; }

    public NotesToolView()
    {
        InitializeComponent();
        // The words that code sets (the guide button) follow the app language while the view is shown.
        Loaded += (_, _) =>
        {
            NotesTextSource.Instance.PropertyChanged += OnNotesTextChanged;
            RefreshLocalizedLabels();
        };
        Unloaded += (_, _) => NotesTextSource.Instance.PropertyChanged -= OnNotesTextChanged;
        // One Formula Inspector for the whole page, shown over its viewport.
        NoteRichTextEditor.SetFormulaInspectorHost(this, NotePageScrollViewer);
        FormulaInspector.For(NotePageScrollViewer).Closed += async (_, backInText) =>
        {
            if (!backInText) await NormalizeTextBlocksAsync();
        };
        // The formatting toolbar shares that host; typing a link or a font name in it is still
        // editing the text block, which is normalized once the keyboard leaves both.
        NoteFormattingToolbar.For(NotePageScrollViewer).SessionEnded += async (_, backInText) =>
        {
            if (!backInText) await NormalizeTextBlocksAsync();
        };
        _scrollPosition = new NotesScrollPositionKeeper(this,
            NotePageScrollViewer, NotePageContentGrid, NoteBlocksItemsControl);
        IsVisibleChanged += OnIsVisibleChanged;
        // Before the text editor's own Paste, on every route to it (Ctrl+V, Shift+Insert, a menu).
        CommandManager.AddPreviewExecutedHandler(this, OnPreviewPasteTable);
        NotePageScrollViewer.PreviewMouseWheel += (_, _) => _imageToggleGeneration++;
        NotePageScrollViewer.PreviewMouseDown += (_, _) => _imageToggleGeneration++;
        DataContextChanged += (_, _) => ObserveImageMetadataOwner();
        // Notes AI: the toolbar of this page's editors finds the assistant through the tree.
        DataContextChanged += (_, e) => NoteFormattingToolbar.SetAssistant(this, (e.NewValue as NotesToolViewModel)?.Ai);
        DataContextChanged += (_, e) => ObserveReader(e.OldValue as NotesToolViewModel, e.NewValue as NotesToolViewModel);
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is NotesToolViewModel old) old.FormulaGuideRequested -= OnFormulaGuideRequested;
            if (e.NewValue is NotesToolViewModel next) next.FormulaGuideRequested += OnFormulaGuideRequested;
        };
        Loaded += (_, _) => ObserveImageMetadataOwner();
        Unloaded += (_, _) =>
        {
            if (_imageMetadataOwner is not null) _imageMetadataOwner.PropertyChanged -= ImageMetadataOwnerChanged;
            _imageMetadataOwner = null;
            _imageToggleGeneration++;
            CancelImageRename();
        };
        NotePageScrollViewer.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.PageDown or Key.PageUp or Key.Home or Key.End or Key.Up or Key.Down)
                _imageToggleGeneration++;
        };
        AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler(OnNotesPreviewMouseDown), true);
        // One selection across the page's paragraphs and table cells.
        SelectionOwnership = new NotesSelectionOwnership(this, NoteBlocksItemsControl);
        NotePageScrollViewer.ScrollChanged += (_, e) =>
        {
            if (e.VerticalChange != 0) _scrolledSinceLastPress = true;
        };
    }

    // WPF counts a press as a double or triple click from button, time and window
    // position alone. A wheel scroll keeps the pointer still while different content
    // moves under it, so an image click, a quick scroll and a text click would arrive as
    // a multi-click on the text (word or whole-line selection). Notes accepts a repeat
    // press only on the same element, with no scroll in between.
    private object? _lastPressOwner;
    private bool _scrolledSinceLastPress;
    internal bool IsRepeatPressGenuine { get; private set; } = true;

    private void OnNotesPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is NotesToolViewModel { IsReaderPage: true }) return; // the reader owns its presses (N11)
        if (OpenFormulaFromRepeatPress(e) || CommitEditingFormulaOnPress(e)) return;

        var owner = PressOwner(e.OriginalSource as DependencyObject);
        IsRepeatPressGenuine = e.ClickCount <= 1
            || (!_scrolledSinceLastPress && ReferenceEquals(owner, _lastPressOwner));
        _lastPressOwner = owner;
        _scrolledSinceLastPress = false;
    }

    private static object? PressOwner(DependencyObject? source) =>
        (object?)FindAncestor<TextBoxBase>(source)
        ?? (object?)FindDataContext<ImageNoteBlock>(source)
        ?? (object?)FindDataContext<FormulaNoteBlock>(source)
        ?? source;

    // The formula a press landed on while closing another formula's editor. Closing an
    // editor can move the blocks below it, so the second press of that double-click may
    // arrive over different content; it still belongs to this formula.
    private FormulaNoteBlock? _formulaPressedWhileClosingEditor;

    private bool OpenFormulaFromRepeatPress(MouseButtonEventArgs e)
    {
        var formula = _formulaPressedWhileClosingEditor;
        _formulaPressedWhileClosingEditor = null;
        if (formula is null
            || e is not { ChangedButton: MouseButton.Left, ClickCount: 2 }
            || DataContext is not NotesToolViewModel viewModel
            || !viewModel.ActiveBlocks.Contains(formula)
            || formula.IsEditing)
        {
            return false;
        }

        e.Handled = true;
        _lastPressOwner = formula;
        _scrolledSinceLastPress = false;
        IsRepeatPressGenuine = true;
        viewModel.BeginFormulaEdit(formula);
        return true;
    }

    /// <summary>
    /// Any press in Notes outside the editing formula's source editor (or that editor's
    /// context menu) commits it first; the press then continues to what was clicked.
    /// Leaving the app is not a press here, so the draft stays open.
    /// </summary>
    private bool CommitEditingFormulaOnPress(MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (DataContext is not NotesToolViewModel viewModel
            || viewModel.ActiveBlocks.OfType<FormulaNoteBlock>().FirstOrDefault(block => block.IsEditing) is not { } editing
            || FindAncestor<TextBox>(source) is { Name: "FormulaSourceEditor" } pressedEditor
                && ReferenceEquals(pressedEditor.DataContext, editing)
            || source is not null && IsWithinContextMenu(source))
        {
            return false;
        }

        var target = FindDataContext<FormulaNoteBlock>(source);
        var pressedText = FindTextBlockEditor(source) is { DataContext: TextNoteBlock text } textEditor
            ? new PressedText(text, text.Text,
                ((INoteTextEditor)textEditor).GetCharacterIndexFromPoint(e.GetPosition(textEditor), true),
                PreviousTextBlock(viewModel, text))
            : null;
        var editorHadFocus = FindDescendants<FrameworkElement>(NoteBlocksItemsControl).OfType<TextBox>()
            .Any(box => box is { Name: "FormulaSourceEditor", IsKeyboardFocusWithin: true }
                && ReferenceEquals(box.DataContext, editing));

        // The model changes synchronously (the save completes later), so the rest of this
        // press already sees the committed or discarded formula.
        _ = viewModel.CommitFormulaEditAsync(editing);
        if (e.ChangedButton == MouseButton.Left && target is not null) _formulaPressedWhileClosingEditor = target;

        if (pressedText is not null && !viewModel.ActiveBlocks.Contains(pressedText.Block)
            && FocusAbsorbedText(viewModel, pressedText))
        {
            e.Handled = true;
            return true;
        }

        // The closed editor may still hold keyboard focus; Notes takes it unless the
        // pressed element takes it itself.
        if (editorHadFocus) Focus();
        return false;
    }

    private sealed record PressedText(TextNoteBlock Block, string Text, int CaretIndex, TextNoteBlock? Previous);

    // A text block's editor: the TextBox or the rich text editor (both INoteTextEditor),
    // addressed in TextNoteBlock.Text offsets.
    /// <summary>
    /// A table copied in Quick Chat becomes a table of the note. Everything else, and a paste
    /// into a table cell (tables do not nest), is the editor's ordinary paste.
    /// </summary>
    private async void OnPreviewPasteTable(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste
            || DataContext is not NotesToolViewModel { IsReadOnly: false } viewModel
            || FindTextBlockEditor(e.OriginalSource as DependencyObject) is not { DataContext: TextNoteBlock block } editor
            || !viewModel.ActiveBlocks.Contains(block)
            || ClipboardTableMarkdown() is not { } markdown) return;

        e.Handled = true;
        var text = (INoteTextEditor)editor;
        FocusTextBlock(await viewModel.PasteMarkdownAsync(block, text.SelectionStart, text.SelectionLength, markdown));
    }

    private static string? ClipboardTableMarkdown()
    {
        string? markdown = null;
        NoteRichTextEditor.ClipboardRetry(() => markdown =
            Clipboard.GetDataObject() is { } data && data.GetDataPresent(NoteRichTextEditor.MarkdownClipboardFormat)
                ? data.GetData(NoteRichTextEditor.MarkdownClipboardFormat) as string
                : null);
        return markdown is not null && ChatMarkdownText.HasTable(markdown) ? markdown : null;
    }

    private static TextBoxBase? FindTextBlockEditor(DependencyObject? source) =>
        FindAncestor<TextBoxBase>(source) is { Name: "TextBlockEditor" } editor and INoteTextEditor ? editor : null;

    private IEnumerable<TextBoxBase> TextBlockEditors() =>
        FindDescendants<FrameworkElement>(NoteBlocksItemsControl).OfType<TextBoxBase>()
            .Where(editor => editor is INoteTextEditor && editor.Name == "TextBlockEditor");

    private static TextNoteBlock? PreviousTextBlock(NotesToolViewModel viewModel, TextNoteBlock block)
    {
        var blocks = viewModel.ActiveBlocks;
        for (var index = blocks.IndexOf(block) - 1; index >= 0; index--)
        {
            if (blocks[index] is TextNoteBlock previous) return previous;
        }

        return null;
    }

    // Discarding an empty formula that split a text block joins the halves again. A
    // press on the second half then places the caret at the same text in the joined block.
    private bool FocusAbsorbedText(NotesToolViewModel viewModel, PressedText pressed)
    {
        if (pressed.Previous is not { } joined
            || !viewModel.ActiveBlocks.Contains(joined)
            || !joined.Text.EndsWith(pressed.Text, StringComparison.Ordinal)
            || TextBlockEditors().FirstOrDefault(box => ReferenceEquals(box.DataContext, joined))
                is not { } editor)
        {
            return false;
        }

        var offset = joined.Text.Length - pressed.Text.Length;
        FocusTextEditor(editor, offset + (pressed.CaretIndex < 0 ? pressed.Text.Length : pressed.CaretIndex));
        return true;
    }

    internal void CaptureDockTransitionScroll()
    {
        _imageToggleGeneration++;
        IsDockTransitionCaptured = true;
        _scrollPosition.Capture();
    }

    internal void ClearDockTransitionScroll() => IsDockTransitionCaptured = false;

    internal void CaptureLayoutChange()
    {
        _imageToggleGeneration++;
        if (!IsDockTransitionCaptured && IsVisible) _scrollPosition.Capture();
    }

    internal void RestoreLayoutChange() => _scrollPosition.Restore();

    internal void RestoreAfterToolbarDrag(Action restorePanel)
    {
        restorePanel();
    }

    public void FocusSearch()
    {
        // Ctrl+F while reading searches the PDF (N13), not the notes.
        if (DataContext is NotesToolViewModel { IsReaderPage: true, ActiveReader: { } reader })
        {
            reader.OpenSearch();
            return;
        }

        // On the note page it finds in this note (N17); in the overview (and Settings) it is the
        // search of all notes, as before. The find bar's "All notes" leads there too.
        if (DataContext is NotesToolViewModel { IsMenuOpen: false, IsSettingsPage: false, ActiveNote: not null })
        {
            OpenFind();
            return;
        }

        FocusNotesSearch();
    }

    private void FocusNotesSearch()
    {
        if (DataContext is NotesToolViewModel viewModel)
        {
            viewModel.IsMenuOpen = true;
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                NotesSearchTextBox.Focus();
                NotesSearchTextBox.SelectAll();
            });
    }

    /// <summary>
    /// The history action a shortcut performs with the current keyboard focus. Text
    /// inputs own their text history; document history needs a non-text focus.
    /// </summary>
    internal NotesHistoryAction ResolveHistoryShortcut(Key key, ModifierKeys modifiers)
    {
        if (DataContext is not NotesToolViewModel viewModel) return NotesHistoryAction.None;
        var focusedTextBox = FindAncestor<TextBoxBase>(Keyboard.FocusedElement as DependencyObject);
        return NotesHistoryShortcutRouter.Route(
            key, modifiers, focusedTextBox is not null,
            focusedTextBox is { Name: "TextBlockEditor" or Controls.NoteTable.NoteTableControl.CellEditorName } and INoteTextEditor,
            viewModel.CanUndoDocumentOperation, viewModel.CanRedoDocumentOperation,
            isTableCellEditor: focusedTextBox is { Name: Controls.NoteTable.NoteTableControl.CellEditorName });
    }

    internal async Task ExecuteDocumentHistoryAsync(NotesHistoryAction action)
    {
        if (DataContext is not NotesToolViewModel viewModel) return;
        if (action == NotesHistoryAction.DocumentUndo)
            await viewModel.UndoDocumentOperationAsync();
        else if (action == NotesHistoryAction.DocumentRedo)
            await viewModel.RedoDocumentOperationAsync();
        else return;
        Focusable = true;
        Keyboard.Focus(this);
    }

    private async void NotesToolView_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        // N11: while the reader shows, the note's shortcuts (undo, delete the selected card, new
        // note, etc.) must not act on the hidden note. The reader handles its own keys.
        if (viewModel.IsReaderPage) return;
        if (HandleFindKey(e))
        {
            e.Handled = true;
            return;
        }

        var focusedTextBox = FindAncestor<TextBoxBase>(Keyboard.FocusedElement as DependencyObject);
        var isNoteEditor = focusedTextBox is { Name: "TextBlockEditor" or Controls.NoteTable.NoteTableControl.CellEditorName } and INoteTextEditor;
        var historyAction = ResolveHistoryShortcut(e.Key, Keyboard.Modifiers);
        if (historyAction == NotesHistoryAction.NativeRedo
            && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
            && isNoteEditor
            && focusedTextBox is { } noteTextBox)
        {
            if (ApplicationCommands.Redo.CanExecute(null, noteTextBox))
                ApplicationCommands.Redo.Execute(null, noteTextBox);
            e.Handled = true;
            return;
        }
        if (historyAction is NotesHistoryAction.NativeUndo or NotesHistoryAction.NativeRedo)
            return; // WPF owns text history and restores its own caret and selection.
        if (historyAction is NotesHistoryAction.DocumentUndo or NotesHistoryAction.DocumentRedo)
        {
            // Claim the key before the history operation awaits its save.
            e.Handled = true;
            await ExecuteDocumentHistoryAsync(historyAction);
            return;
        }
        if (e.Key is Key.Z or Key.Y
            && Keyboard.Modifiers is ModifierKeys.Control
                or (ModifierKeys.Control | ModifierKeys.Shift))
            return;

        if (focusedTextBox is null && Keyboard.Modifiers == ModifierKeys.None
            && viewModel.SelectedImageBlock is { } selected)
        {
            if (e.Key == Key.F2)
            {
                BeginImageRename(selected);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Space && Keyboard.FocusedElement is not ToggleButton)
            {
                await ToggleImageCollapsedAsync(selected);
                e.Handled = true;
                return;
            }
        }
        if (focusedTextBox is TextBox { Name: "ImageTitleEditor" or "FormulaSourceEditor" }) return;

        // A selected document card (N9): Delete or Backspace removes it (Ctrl+Z brings it back).
        if (focusedTextBox is null
            && Keyboard.Modifiers == ModifierKeys.None
            && e.Key is Key.Delete or Key.Back
            && viewModel.SelectedDocumentBlock is { } selectedDocument)
        {
            e.Handled = true; // claimed before the save awaits
            await viewModel.DeleteDocumentAsync(selectedDocument);
            Focus();
            return;
        }

        // A selected formula is a structural block, like a selected image.
        if (focusedTextBox is null && viewModel.SelectedFormulaBlock is not null)
        {
            var handled = HandleSelectedFormulaKeyAsync(e.Key, Keyboard.Modifiers);
            if (!handled.IsCompleted || handled.Result)
            {
                e.Handled = true; // claimed before any save awaits
                await handled;
                return;
            }
        }

        if (e.Key == Key.C
            && Keyboard.Modifiers == ModifierKeys.Control
            && viewModel.SelectedImageBlock is not null)
        {
            CopySelectedImage(viewModel);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.X
            && Keyboard.Modifiers == ModifierKeys.Control
            && viewModel.SelectedImageBlock is not null)
        {
            if (CopySelectedImage(viewModel))
            {
                await viewModel.DeleteSelectedImageAsync();
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back
            && Keyboard.Modifiers == ModifierKeys.None
            && FindTextBlockEditor(Keyboard.FocusedElement as DependencyObject) is { DataContext: TextNoteBlock emptyText } editor
            && editor is INoteTextEditor { Text.Length: 0, CaretIndex: 0 })
        {
            var previous = await viewModel.MergeEmptyTextBlockBackwardAsync(emptyText);
            if (!viewModel.ActiveBlocks.Contains(emptyText))
            {
                FocusTextBlock(previous);
                e.Handled = true;
                return;
            }
        }

        if (e.Key is Key.Delete or Key.Back
            && Keyboard.Modifiers == ModifierKeys.None
            && viewModel.SelectedImageBlock is not null
            && (e.Key != Key.Back
                || Keyboard.FocusedElement is not TextBoxBase))
        {
            await viewModel.DeleteSelectedImageAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.V
            && Keyboard.Modifiers == ModifierKeys.Control
            && Clipboard.ContainsImage())
        {
            var pngBytes = GetClipboardPngBytes();
            if (pngBytes is not null
                && FindDataContext<TextNoteBlock>(e.OriginalSource as DependencyObject) is { } textBlock
                && FindTextBlockEditor(e.OriginalSource as DependencyObject) is INoteTextEditor textBox)
            {
                e.Handled = true;
                var next = await viewModel.InsertClipboardImageAsync(
                    textBlock,
                    textBox.SelectionStart,
                    textBox.SelectionLength,
                    pngBytes,
                    GetAvailableImageWidth());
                FocusTextBlock(next);
            }
            else if (pngBytes is not null && viewModel.SelectedImageBlock is { } selectedImage)
            {
                e.Handled = true;
                var next = await viewModel.InsertClipboardImageAfterBlockAsync(
                    selectedImage,
                    pngBytes,
                    GetAvailableImageWidth());
                FocusTextBlock(next);
            }

            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control
            && Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift))
        {
            return;
        }

        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            viewModel.NewNoteCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.N
                 && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            viewModel.NewTemporaryNoteCommand.Execute(null);
            e.Handled = true;
        }
    }

    // The Settings page takes the overview's place; Back returns to the note (N7D). The
    // keyboard follows, so it is never left on a control that has just been hidden: to the
    // page's Back button (Tab goes on to the settings), then back into the note's text where
    // it was (the editor keeps its caret and selection; the page keeps its scroll), or to the
    // Settings row when Back had to show the overview. WPF draws the focus cue only for
    // keyboard users, so a pointer user sees nothing change.
    private void NotesSettingsPage_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsDockTransitionCaptured) return;
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (NotesSettingsPage.IsVisible && NotesSettingsShell.Template?.FindName("BackButton", NotesSettingsShell) is Button back)
                    back.Focus();
            });
        }
        else if (DataContext is NotesToolViewModel { IsMenuOpen: true })
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (NotesSettingsButton.IsVisible) NotesSettingsButton.Focus();
            });
        }
        else
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, ReturnToTheNote);
        }
    }

    // The guide opens and closes under its button; it stays as it was while Settings is open.
    // It opens in the app's language; its own switch changes only the guide, while it stays open.
    private void FormulaGuideButton_OnClick(object sender, RoutedEventArgs e) =>
        SetFormulaGuideOpen(FormulaGuide.Visibility != Visibility.Visible);

    private void OnFormulaGuideRequested(object? sender, EventArgs e) =>
        // After the settings page has been laid out, so the guide can be brought into view.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => SetFormulaGuideOpen(true));

    private void OnNotesTextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        Dispatcher.BeginInvoke(RefreshLocalizedLabels);

    private void RefreshLocalizedLabels()
    {
        var open = FormulaGuide.Visibility == Visibility.Visible;
        FormulaGuideButton.Content = open ? NotesTextSource.Instance.Text.HideFormulaShortcuts : NotesTextSource.Instance.Text.FormulaShortcutsGuide;
        if (NoteFindBar.Visibility == Visibility.Visible) ShowFindMatches(bringIntoView: false);
    }

    private void SetFormulaGuideOpen(bool open)
    {
        if (open && DataContext is NotesToolViewModel viewModel) FormulaGuide.GuideLanguage = viewModel.ApplicationLanguage;
        FormulaGuide.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        FormulaGuideButton.Content = open ? NotesTextSource.Instance.Text.HideFormulaShortcuts : NotesTextSource.Instance.Text.FormulaShortcutsGuide;
        if (open) FormulaGuide.BringIntoView();
    }

    private async void PreviousNoteButton_OnClick(object sender, RoutedEventArgs e) => await GoToNeighbourNoteAsync(previous: true);

    private async void NextNoteButton_OnClick(object sender, RoutedEventArgs e) => await GoToNeighbourNoteAsync(previous: false);

    /// <summary>
    /// Previous/Next note: the note's pending changes are saved and the note switches as when it
    /// is chosen in the list. From the keyboard, focus stays on the chevron for the next press
    /// (on the other one at the end of the list); after a click it returns to the Notes view.
    /// </summary>
    internal async Task GoToNeighbourNoteAsync(bool previous)
    {
        if (DataContext is not NotesToolViewModel viewModel) return;
        var pressed = previous ? PreviousNoteButton : NextNoteButton;
        var other = previous ? NextNoteButton : PreviousNoteButton;
        var fromKeyboard = pressed.IsKeyboardFocused && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        await (previous ? viewModel.GoToPreviousNoteAsync() : viewModel.GoToNextNoteAsync());
        if (!fromKeyboard) Focus();
        else if (!pressed.IsEnabled && other.IsEnabled) other.Focus();
        else if (!pressed.IsEnabled) Focus();
    }

    private void ReturnToTheNote()
    {
        if (_lastTextEditor?.TryGetTarget(out var editor) != true || editor is null
            || !editor.IsVisible || !IsAncestorOf(editor))
        {
            return;
        }

        var offset = NotePageScrollViewer.VerticalOffset;
        editor.Focus();
        if (NotePageScrollViewer.VerticalOffset != offset) NotePageScrollViewer.ScrollToVerticalOffset(offset);
    }

    /// <summary>
    /// Puts the keyboard in the input of the page shown: the note's text (where the caret was
    /// last), or the overview's search. Settings and the PDF reader have none. The page is not
    /// scrolled.
    /// </summary>
    internal bool FocusPrimaryInput()
    {
        if (DataContext is not NotesToolViewModel viewModel) return false;
        // The overview opens above every page, Settings and the reader included.
        if (viewModel.IsMenuOpen || viewModel.ActiveNote is null)
            return PanelWindow.IsUsableInput(NotesSearchTextBox) && NotesSearchTextBox.Focus();
        if (viewModel.IsSettingsPage || viewModel.IsReaderPage) return false;

        var editor = _lastTextEditor?.TryGetTarget(out var last) == true && last is TextBoxBase text
            && PanelWindow.IsUsableInput(text) && IsAncestorOf(text)
                ? text
                : PanelWindow.FindInput(NotePageScrollViewer, "TextBlockEditor");
        if (editor is null) return false;
        var offset = NotePageScrollViewer.VerticalOffset;
        var focused = editor.Focus();
        if (NotePageScrollViewer.VerticalOffset != offset) NotePageScrollViewer.ScrollToVerticalOffset(offset);
        return focused;
    }

    /// <summary>The input belongs to the note page, and another page or the overview lies over it.</summary>
    internal bool IsCovered(TextBoxBase input) =>
        DataContext is NotesToolViewModel viewModel
        && (viewModel.IsMenuOpen || viewModel.IsSettingsPage || viewModel.IsReaderPage)
        && (NotePageScrollViewer.IsAncestorOf(input) || ReferenceEquals(input, NoteFindTextBox));

    // The note text the keyboard was last in, for coming back from the Settings page.
    private WeakReference<Control>? _lastTextEditor;

    private void TextBlockEditor_OnGotKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        if (sender is Control editor) _lastTextEditor = new WeakReference<Control>(editor);
        if (DataContext is NotesToolViewModel viewModel)
        {
            viewModel.SelectImage(null);
        }

    }

    private async void TextBlockEditor_OnLostKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        // Editing a formula in the Formula Inspector is still editing this block: normalizing
        // (and possibly merging) it now would replace the formula being edited. The block is
        // normalized when the Inspector closes without returning to the text. The same holds
        // for the formatting toolbar's link field and font search (N6).
        if (FormulaInspector.Contains(e.NewFocus as DependencyObject)
            || NoteFormattingToolbar.Contains(e.NewFocus as DependencyObject))
        {
            return;
        }

        await NormalizeTextBlocksAsync();
    }

    private async Task NormalizeTextBlocksAsync()
    {
        if (DataContext is NotesToolViewModel viewModel)
        {
            await viewModel.NormalizeActiveTextBlocksAsync();
        }
    }

    private void TextBlockEditor_OnPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || sender is not TextBoxBase element || element is not INoteTextEditor textBox)
        {
            return;
        }

        var characterIndex = textBox.GetCharacterIndexFromPoint(e.GetPosition(element), true);
        if (!IsRepeatPressGenuine)
        {
            // Not a real double/triple click on this text: place the caret like a single
            // click instead of letting TextBox select a word or this view select a line.
            element.Focus();
            textBox.Select(characterIndex < 0 ? textBox.CaretIndex : characterIndex, 0);
            e.Handled = true;
            return;
        }

        if (e.ClickCount != 3)
        {
            return;
        }

        var selection = NotesTextSelection.GetLogicalLine(
            textBox.Text,
            characterIndex < 0 ? textBox.CaretIndex : characterIndex);
        element.Focus();
        textBox.Select(selection.Start, selection.Length);
        e.Handled = true;
    }

    private void NotePage_OnPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<TextBoxBase>(source) is not null
            || FindAncestor<Image>(source) is not null
            || FindAncestor<Thumb>(source) is not null
            || FindAncestor<ScrollBar>(source) is not null
            || FindDataContext<ImageNoteBlock>(source) is not null
            || FindDataContext<LinkListNoteBlock>(source) is not null
            || FindDataContext<FormulaNoteBlock>(source) is not null
            || FindDataContext<DocumentNoteBlock>(source) is not null // its card and Open externally handle their own presses
            || FindDataContext<TableNoteBlock>(source) is not null // its cells and actions handle their own presses
            || DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        // A press on the page itself (including the space beside an image) never
        // belongs to an image.
        viewModel.SelectImage(null);

        if (FindInsertionZone(source) is not null)
        {
            return;
        }

        var editors = TextBlockEditors()
            .Where(editor => editor.DataContext is TextNoteBlock)
            .Select(editor => new
            {
                Editor = editor,
                Top = editor.TranslatePoint(new Point(0, 0), NoteBlocksItemsControl).Y,
                Bottom = editor.TranslatePoint(
                    new Point(0, editor.ActualHeight),
                    NoteBlocksItemsControl).Y
            })
            .OrderBy(item => item.Top)
            .ToArray();

        if (editors.Length == 0) return;

        var clickY = e.GetPosition(NoteBlocksItemsControl).Y;
        var target = NotesPageFocusResolver.Resolve(
            clickY,
            editors.Select(item => new EditableTextBounds(
                item.Top,
                item.Bottom,
                ((INoteTextEditor)item.Editor).Text.Length)).ToArray())!.Value;
        FocusTextEditor(
            editors[target.BlockIndex].Editor,
            target.CaretIndex);
        e.Handled = true;
    }

    private void ImageBlock_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Presses inside the rename field belong to that field.
        if (FindAncestor<TextBoxBase>(e.OriginalSource as DependencyObject) is not null) return;
        if (DataContext is NotesToolViewModel viewModel
            && FindDataContext<ImageNoteBlock>(e.OriginalSource as DependencyObject) is { } image)
        {
            viewModel.SelectImage(image);
            if (e.ClickCount == 2 && IsRepeatPressGenuine
                && FindAncestor<Image>(e.OriginalSource as DependencyObject) is not null)
            {
                OpenImageViewer(image);
            }

            Focus();
            e.Handled = true;
        }
    }

    private void ObserveImageMetadataOwner()
    {
        var next = DataContext as NotesToolViewModel;
        if (ReferenceEquals(next, _imageMetadataOwner)) return;
        if (_imageMetadataOwner is not null) _imageMetadataOwner.PropertyChanged -= ImageMetadataOwnerChanged;
        _imageMetadataOwner = next;
        if (next is not null) next.PropertyChanged += ImageMetadataOwnerChanged;
        _imageToggleGeneration++;
        CancelImageRename();
    }

    private void ImageMetadataOwnerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotesToolViewModel.ActiveNote)
            || _renamingImage is not null && _imageMetadataOwner?.ActiveBlocks.Contains(_renamingImage) != true)
        {
            _imageToggleGeneration++;
            CancelImageRename();
        }
    }

    internal void BeginImageRename(ImageNoteBlock image)
    {
        CancelImageRename();
        if (DataContext is not NotesToolViewModel { IsReadOnly: false } vm || !vm.ActiveBlocks.Contains(image)) return;
        vm.SelectImage(image);
        _renamingImage = image;
        image.TitleDraft = image.DisplayTitle;
        image.IsRenamingTitle = true;
    }

    internal void CancelImageRename()
    {
        if (_renamingImage is not { } image) return;
        _renamingImage = null;
        image.IsRenamingTitle = false;
        image.TitleDraft = string.Empty;
    }

    internal async Task CommitImageRenameAsync()
    {
        if (_renamingImage is not { } image || DataContext is not NotesToolViewModel vm) return;
        var title = image.TitleDraft;
        CancelImageRename();
        await vm.RenameImageAsync(image, title);
        Focus();
    }

    internal async Task ToggleImageCollapsedAsync(ImageNoteBlock image)
    {
        if (DataContext is not NotesToolViewModel vm || !vm.ActiveBlocks.Contains(image)) return;
        _scrollPosition.Cancel();
        CancelImageRename();
        var container = NoteBlocksItemsControl.ItemContainerGenerator.ContainerFromItem(image) as FrameworkElement;
        var anchor = container is null ? null : FindDescendants<FrameworkElement>(container)
            .OfType<FrameworkElement>().FirstOrDefault(element => element.Name == "ImageHeader");
        var before = anchor?.TranslatePoint(new Point(), NotePageScrollViewer).Y;
        var noteId = vm.ActiveNote?.Id;
        var generation = ++_imageToggleGeneration;
        var save = vm.ToggleImageCollapsedAsync(image);
        NotePageScrollViewer.UpdateLayout();
        RestoreAnchor();
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RestoreAnchor);
        await save;

        void RestoreAnchor()
        {
            if (generation != _imageToggleGeneration || vm.ActiveNote?.Id != noteId
                || !vm.ActiveBlocks.Contains(image) || anchor is null || before is null) return;
            NotePageScrollViewer.UpdateLayout();
            var after = anchor.TranslatePoint(new Point(), NotePageScrollViewer).Y;
            NotePageScrollViewer.ScrollToVerticalOffset(NotePageScrollViewer.VerticalOffset + after - before.Value);
        }
    }

    private async void ImageDisclosure_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not FrameworkElement { DataContext: ImageNoteBlock image }) return;
        e.Handled = true;
        await ToggleImageCollapsedAsync(image);
    }

    private async void ImageDisclosure_OnClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: ImageNoteBlock image })
            await ToggleImageCollapsedAsync(image);
    }

    private void ImageRenameMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextImage(sender) is { } image) BeginImageRename(image);
    }

    private async void ImageCollapseMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextImage(sender) is { } image) await ToggleImageCollapsedAsync(image);
    }

    private async void ImageTitleEditor_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await CommitImageRenameAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; CancelImageRename(); Focus(); }
    }

    // The toolbar takes the keyboard when its cube is pressed to move the panel: a title being
    // typed waits for it, like a formula draft does.
    private static bool IsToolbarFocus(IInputElement? focus) =>
        focus is DependencyObject element && Window.GetWindow(element) is ToolbarWindow;

    private void ImageTitleEditor_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!IsToolbarFocus(e.NewFocus)) CancelImageRename();
    }

    private void ImageTitleEditor_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsDockTransitionCaptured || sender is not TextBox editor || !editor.IsVisible) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!editor.IsVisible || editor.DataContext is not ImageNoteBlock { IsRenamingTitle: true }) return;
            GroupedTextHistory.Reset(editor);
            editor.Focus();
            editor.SelectAll();
        });
    }

    internal void OpenImageViewer(ImageNoteBlock image)
    {
        if (DataContext is not NotesToolViewModel viewModel || viewModel.ActiveNote is not { } note) return;
        var items = ImageViewerItem.Snapshot(note);
        var initialIndex = items.ToList().FindIndex(item => item.BlockId == image.Id);
        if (initialIndex < 0)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var placementService = new WindowPlacementService();
        var monitors = placementService.GetMonitors();
        var handle = owner is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        var monitor = handle != IntPtr.Zero
            ? WindowPlacementCalculator.SelectMonitor(
                placementService.GetWindowBounds(handle),
                monitors)
            : monitors.First(monitor => monitor.IsPrimary);
        var viewer = new ImageViewerWindow(items, initialIndex, monitor);
        if (owner is not null)
        {
            viewer.Owner = owner;
        }

        // Leave text focus before the modal opens. Restoring Notes focus afterward
        // must not reveal an old text caret or change the clicked image selection.
        Focus();
        viewer.ShowDialog();
        if (ReferenceEquals(viewModel.ActiveNote, note) && note.Blocks.Contains(image))
            viewModel.SelectImage(image);
        Focus();
    }

    private void TextBlockCopyMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBlock(sender) is { } block
            && DataContext is NotesToolViewModel viewModel)
        {
            viewModel.CopyTextBlock(block);
        }
    }

    private async void TextBlockCutMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBlock(sender) is { } block
            && DataContext is NotesToolViewModel viewModel)
        {
            FocusTextBlock(await viewModel.CutTextBlockAsync(block));
        }
    }

    private async void TextBlockDeleteMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBlock(sender) is { } block
            && DataContext is NotesToolViewModel viewModel)
        {
            FocusTextBlock(await viewModel.DeleteTextBlockAsync(block));
        }
    }

    private async void InsertionAddTextMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetInsertionZone(sender) is not { } zone
            || DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        FocusTextBlock(await viewModel.InsertTextBlockBeforeAsync(zone.Tag as NoteBlock));
    }

    private async void InsertionInsertFormulaMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetInsertionZone(sender) is not { } zone || DataContext is not NotesToolViewModel viewModel) return;
        await viewModel.InsertFormulaBeforeAsync(zone.Tag as NoteBlock);
    }

    private async void TextBlockInsertFormulaMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBox(sender) is not { DataContext: TextNoteBlock block } contextEditor
            || contextEditor is not INoteTextEditor textBox
            || DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        await viewModel.InsertFormulaIntoTextAsync(block, textBox.SelectionStart, textBox.SelectionLength);
    }

    // A click selects the formula with Notes focused (Delete, Cut, Copy, Enter, F2 and
    // Ctrl+Z act on it); a genuine double-click opens its source editor.
    private void FormulaBlock_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<TextBoxBase>(source) is not null
            || FindAncestor<ScrollBar>(source) is not null
            || DataContext is not NotesToolViewModel viewModel
            || FindDataContext<FormulaNoteBlock>(source) is not { IsEditing: false } formula)
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount == 2 && IsRepeatPressGenuine)
        {
            viewModel.BeginFormulaEdit(formula);
            return;
        }

        viewModel.SelectFormula(formula);
        Focus();
    }

    private void FormulaBlock_OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<TextBoxBase>(source) is not null
            || DataContext is not NotesToolViewModel viewModel
            || FindDataContext<FormulaNoteBlock>(source) is not { IsEditing: false } formula)
        {
            return;
        }

        viewModel.SelectFormula(formula);
        Focus();
    }

    private void FormulaEditMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel && GetContextFormula(sender) is { } formula)
            viewModel.BeginFormulaEdit(formula);
    }

    private void FormulaCopyMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel && GetContextFormula(sender) is { } formula)
            viewModel.CopyFormula(formula);
    }

    private async void FormulaCutMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NotesToolViewModel viewModel || GetContextFormula(sender) is not { } formula) return;
        Focus();
        await viewModel.CutFormulaAsync(formula);
    }

    private async void FormulaDeleteMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NotesToolViewModel viewModel || GetContextFormula(sender) is not { } formula) return;
        Focus();
        await viewModel.DeleteFormulaAsync(formula);
    }

    private static FormulaNoteBlock? GetContextFormula(object sender) =>
        (sender as MenuItem)?.DataContext as FormulaNoteBlock;

    // Enter and Ctrl+Enter commit, Shift+Enter is a new line, Esc cancels the draft.
    private async void FormulaSourceEditor_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: FormulaNoteBlock formula }
            || DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        if (ResolveFormulaEditorKey(e.Key, Keyboard.Modifiers) == FormulaEditorKeyAction.None) return;
        e.Handled = true;
        await HandleFormulaEditorKeyAsync(viewModel, formula, e.Key, Keyboard.Modifiers);
    }

    /// <summary>
    /// Enter/F2 edit, Delete/Backspace delete, Ctrl+C copies the source, Ctrl+X cuts.
    /// True when the key belongs to the selected formula.
    /// </summary>
    internal async Task<bool> HandleSelectedFormulaKeyAsync(Key key, ModifierKeys modifiers)
    {
        if (DataContext is not NotesToolViewModel viewModel
            || viewModel.SelectedFormulaBlock is not { } formula)
        {
            return false;
        }

        switch (key, modifiers)
        {
            case (Key.Enter or Key.F2, ModifierKeys.None):
                viewModel.BeginFormulaEdit(formula);
                return true;
            case (Key.Delete or Key.Back, ModifierKeys.None):
                await viewModel.DeleteFormulaAsync(formula);
                Focus();
                return true;
            case (Key.C, ModifierKeys.Control):
                viewModel.CopyFormula(formula);
                return true;
            case (Key.X, ModifierKeys.Control):
                await viewModel.CutFormulaAsync(formula);
                Focus();
                return true;
            default:
                return false;
        }
    }

    internal async Task HandleFormulaEditorKeyAsync(
        NotesToolViewModel viewModel,
        FormulaNoteBlock formula,
        Key key,
        ModifierKeys modifiers)
    {
        switch (ResolveFormulaEditorKey(key, modifiers))
        {
            case FormulaEditorKeyAction.Cancel:
                await viewModel.CancelFormulaEditAsync(formula);
                FinishFormulaEditing(viewModel, formula);
                break;
            case FormulaEditorKeyAction.Commit:
                await viewModel.CommitFormulaEditAsync(formula);
                FinishFormulaEditing(viewModel, formula);
                break;
        }
    }

    internal enum FormulaEditorKeyAction { None, Commit, Cancel }

    /// <summary>Esc cancels; Enter and Ctrl+Enter commit; Shift+Enter stays a new line.</summary>
    internal static FormulaEditorKeyAction ResolveFormulaEditorKey(Key key, ModifierKeys modifiers) => key switch
    {
        Key.Escape when modifiers == ModifierKeys.None => FormulaEditorKeyAction.Cancel,
        Key.Enter when modifiers is ModifierKeys.None or ModifierKeys.Control => FormulaEditorKeyAction.Commit,
        _ => FormulaEditorKeyAction.None
    };

    // After the editor closes by keyboard, the formula stays selected with Notes
    // focused, so Ctrl+Z undoes the edit as one document step.
    private void FinishFormulaEditing(NotesToolViewModel viewModel, FormulaNoteBlock formula)
    {
        if (viewModel.ActiveBlocks.Contains(formula)) viewModel.SelectFormula(formula);
        Focus();
    }

    // Tabbing away inside Notes commits (presses commit in OnNotesPreviewMouseDown). Focus
    // that leaves the window (another app or another FloatingTools window) or enters the
    // editor's own context menu keeps the draft open.
    private async void FormulaSourceEditor_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { DataContext: FormulaNoteBlock { IsEditing: true } formula } editor
            || DataContext is not NotesToolViewModel viewModel
            || e.NewFocus is not DependencyObject newFocus
            || IsWithinContextMenu(newFocus)
            || IsAncestorOrSelf(editor, newFocus)
            || !ReferenceEquals(Window.GetWindow(newFocus), Window.GetWindow(editor)))
        {
            return;
        }

        await viewModel.CommitFormulaEditAsync(formula);
    }

    private static bool IsWithinContextMenu(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = GetParent(current))
        {
            if (current is ContextMenu) return true;
        }

        return false;
    }

    private static bool IsAncestorOrSelf(DependencyObject ancestor, DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }

        return false;
    }

    // An opened editor takes focus once it is laid out: when its trigger shows it, or
    // when a new formula's template is created already in edit mode.
    private void FormulaSourceEditor_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox editor) FocusFormulaEditorWhenReady(editor);
    }

    private void FormulaSourceEditor_OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } editor) FocusFormulaEditorWhenReady(editor);
    }

    private void FocusFormulaEditorWhenReady(TextBox editor) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!editor.IsVisible
                || editor.DataContext is not FormulaNoteBlock { IsEditing: true }
                || editor.IsKeyboardFocusWithin
                || ReferenceEquals(FocusManager.GetFocusedElement(Window.GetWindow(editor)), editor))
            {
                return;
            }

            // If the window is not active right now, keyboard focus cannot move; make the
            // editor the window's focused element so activation returns straight to it.
            if (!editor.Focus())
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(editor), editor);
            editor.CaretIndex = editor.Text.Length;
            GroupedTextHistory.Reset(editor);
        });

    private async void InsertionCaptureImageMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetInsertionZone(sender) is not { } zone) return;
        await CaptureImageAsync(new NotesImageInsertionTarget.Boundary(zone.Tag as NoteBlock));
    }

    private async void TextBlockCaptureImageMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBox(sender) is not { DataContext: TextNoteBlock block } contextEditor
            || contextEditor is not INoteTextEditor textBox) return;
        await CaptureImageAsync(new NotesImageInsertionTarget.Text(
            block, textBox.SelectionStart, textBox.SelectionLength));
    }

    private async void ImageCaptureImageMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextImage(sender) is not { } image) return;
        await CaptureImageAsync(new NotesImageInsertionTarget.AfterBlock(image));
    }

    // ------------------------------------------------------------------ tables

    private async void InsertionInsertTableMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetInsertionZone(sender) is not { } zone) return;
        await InsertTableAsync(new NotesImageInsertionTarget.Boundary(zone.Tag as NoteBlock));
    }

    private async void TextBlockInsertTableMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBox(sender) is not { DataContext: TextNoteBlock block } contextEditor
            || contextEditor is not INoteTextEditor textBox) return;
        await InsertTableAsync(new NotesImageInsertionTarget.Text(
            block, textBox.SelectionStart, textBox.SelectionLength));
    }

    /// <summary>Insert table: a new empty table at the target, with the keyboard in its first cell.</summary>
    internal async Task<TableNoteBlock?> InsertTableAsync(NotesImageInsertionTarget target)
    {
        if (DataContext is not NotesToolViewModel viewModel) return null;
        var table = await viewModel.InsertTableAsync(target);
        if (table is null) return null;
        UpdateLayout();
        FindTableControl(table)?.FocusCell(0, 0);
        return table;
    }

    internal Controls.NoteTable.NoteTableControl? FindTableControl(TableNoteBlock table) =>
        FindDescendants<FrameworkElement>(NoteBlocksItemsControl).OfType<Controls.NoteTable.NoteTableControl>()
            .FirstOrDefault(control => ReferenceEquals(control.Table, table));

    // ------------------------------------------------------------------ documents (N9)

    private async void InsertionAddPdfMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetInsertionZone(sender) is not { } zone) return;
        await AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(zone.Tag as NoteBlock));
    }

    private async void TextBlockAddPdfMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextTextBox(sender) is not { DataContext: TextNoteBlock block } contextEditor
            || contextEditor is not INoteTextEditor textBox) return;
        await AddPdfDocumentAsync(new NotesImageInsertionTarget.Text(
            block, textBox.SelectionStart, textBox.SelectionLength));
    }

    /// <summary>
    /// Add PDF…: the target is fixed when the action starts (the picker is modal). The new
    /// card is selected with the keyboard on it, so Delete removes and Ctrl+Z takes it back.
    /// </summary>
    internal async Task<DocumentNoteBlock?> AddPdfDocumentAsync(NotesImageInsertionTarget target)
    {
        if (DataContext is not NotesToolViewModel viewModel) return null;
        var document = await viewModel.AddPdfDocumentAsync(target);
        if (document is not null) FocusDocumentCard(document);
        return document;
    }

    private void FocusDocumentCard(DocumentNoteBlock document)
    {
        UpdateLayout();
        if (FindDocumentCard(document) is { } card) card.Focus();
    }

    internal Border? FindDocumentCard(DocumentNoteBlock document) =>
        FindDescendants<FrameworkElement>(this).OfType<Border>().FirstOrDefault(border => border.Name == "DocumentCard" && ReferenceEquals(border.DataContext, document));

    private void DocumentBlock_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) is not null
            || DataContext is not NotesToolViewModel viewModel
            || sender is not FrameworkElement { DataContext: DocumentNoteBlock document } card)
        {
            return;
        }

        viewModel.SelectDocument(document);
        card.Focus();
        e.Handled = true;
        // A double-click reads it here (N11); it never opens another app.
        if (e.ClickCount == 2 && document.IsAvailable) _ = ReadDocumentAsync(document);
    }

    // Enter on a focused card reads it (N11), like its Read button.
    private void DocumentBlock_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None
            || sender is not FrameworkElement { DataContext: DocumentNoteBlock document }
            || !document.IsAvailable)
            return;
        e.Handled = true;
        _ = ReadDocumentAsync(document);
    }

    private async void DocumentReadButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DocumentNoteBlock document }) await ReadDocumentAsync(document);
    }

    private async void DocumentReadMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is DocumentNoteBlock document) await ReadDocumentAsync(document);
    }

    /// <summary>Opens a document of the note in the internal reader (N11).</summary>
    internal Task<NotePdfReaderViewModel?> ReadDocumentAsync(DocumentNoteBlock document) =>
        DataContext is NotesToolViewModel viewModel ? viewModel.OpenDocumentInReaderAsync(document) : Task.FromResult<NotePdfReaderViewModel?>(null);

    private void ObserveReader(NotesToolViewModel? old, NotesToolViewModel? current)
    {
        if (old is not null) old.ReaderClosed -= ViewModel_OnReaderClosed;
        if (current is not null) current.ReaderClosed += ViewModel_OnReaderClosed;
    }

    // Back from the reader: the keyboard returns to the document's card in the note.
    private void ViewModel_OnReaderClosed(object? sender, DocumentNoteBlock document) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (DataContext is NotesToolViewModel { IsReaderPage: false } viewModel && viewModel.ActiveBlocks.Contains(document))
                FocusDocumentCard(document);
        });

    private void DocumentBlock_OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel && sender is FrameworkElement { DataContext: DocumentNoteBlock document })
            viewModel.SelectDocument(document);
    }

    // The card, or its Open externally button, taking the keyboard selects the document.
    private void DocumentBlock_OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel && sender is FrameworkElement { DataContext: DocumentNoteBlock document })
            viewModel.SelectDocument(document);
    }

    private async void DocumentOpenButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel && sender is FrameworkElement { DataContext: DocumentNoteBlock document })
            await viewModel.OpenDocumentExternallyAsync(document);
    }

    private async void DocumentOpenMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel && (sender as MenuItem)?.DataContext is DocumentNoteBlock document)
            await viewModel.OpenDocumentExternallyAsync(document);
    }

    private async void DocumentRemoveMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NotesToolViewModel viewModel || (sender as MenuItem)?.DataContext is not DocumentNoteBlock document) return;
        Focus();
        await viewModel.DeleteDocumentAsync(document);
    }

    /// <summary>
    /// The target is fixed when the action starts; the panel is away while the user
    /// selects a region. A new screenshot is selected with Notes focused, like a clicked
    /// image, so Delete, Cut, and Ctrl+Z act on it. A cancelled capture changes nothing.
    /// </summary>
    internal async Task<ImageNoteBlock?> CaptureImageAsync(NotesImageInsertionTarget target)
    {
        if (DataContext is not NotesToolViewModel viewModel) return null;
        var image = await viewModel.CaptureImageAsync(target, GetAvailableImageWidth());
        if (image is null || !ReferenceEquals(viewModel.SelectedImageBlock, image)) return image;

        Focus();
        await Dispatcher.InvokeAsync(() =>
        {
            if (NoteBlocksItemsControl.ItemContainerGenerator.ContainerFromItem(image)
                is FrameworkElement container)
            {
                container.BringIntoView();
            }
        }, DispatcherPriority.Loaded);
        return image;
    }

    private async void InsertionAddLinkListMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetInsertionZone(sender) is not { } zone || DataContext is not NotesToolViewModel viewModel) return;
        var block = await viewModel.InsertLinkListBlockBeforeAsync(zone.Tag as NoteBlock);
        if (block is not null) FocusLinkListBlock(block);
    }

    private void TrailingInsertionZone_OnMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        InsertionZone_OnMouseLeftButtonDown(sender, e);
    }

    private void InsertionZone_OnMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left
            || sender is not Border zone
            || DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        var insertionIndex = ReferenceEquals(zone, TrailingInsertionZone)
            ? viewModel.ActiveBlocks.Count
            : zone.Tag is NoteBlock anchor
                ? viewModel.ActiveBlocks.IndexOf(anchor)
                : -1;
        if (insertionIndex < 0)
        {
            return;
        }

        switch (InsertionZoneFocusResolver.Resolve(viewModel.ActiveBlocks, insertionIndex))
        {
            case TextNoteBlock textBlock:
                FocusTextBlock(textBlock);
                break;
            case LinkListNoteBlock linkListBlock:
                FocusLinkListBlock(linkListBlock);
                break;
        }

        e.Handled = true;
    }

    private void ImageBlock_OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<TextBoxBase>(e.OriginalSource as DependencyObject) is not null) return;
        if (DataContext is NotesToolViewModel viewModel
            && FindDataContext<ImageNoteBlock>(e.OriginalSource as DependencyObject) is { } image)
        {
            viewModel.SelectImage(image);
            // Like a left click: leave the text editor so the context menu's structural
            // actions, and Ctrl+Z after them, belong to document history.
            Focus();
        }
    }

    private void ImageResizeThumb_OnDragStarted(
        object sender,
        DragStartedEventArgs e)
    {
        if (sender is not Thumb { DataContext: ImageNoteBlock image })
        {
            return;
        }

        if (_imageResizeSession is not null)
        {
            return;
        }

        // Read-only notes show no handles; a drag that still arrives changes nothing.
        if (DataContext is NotesToolViewModel { CanEdit: false }) return;
        var available = GetAvailableImageWidth();
        var corner = (sender as FrameworkElement)?.Tag as string ?? "BottomRight";
        // The drag's snapshot: the width the image is shown at now, the page's room for it, and
        // the pointer in screen coordinates. Every later size is computed from this alone — never
        // from the image or the page as they are laid out during the drag, which move as it
        // resizes (the page scrolls, reflows, and mirrors with a right-to-left interface).
        _imageResizeSession = new ImageResizeSession(
            image,
            new NotesImageResizeState(
                NoteImageLayout.Width(image, available),
                NotesToolViewModel.MinimumImageWidth,
                available),
            ScreenPointer(this),
            // N15: the image is centred and drawn left to right, so a left corner grows it when
            // dragged left (on the screen), a top corner when dragged up.
            corner.EndsWith("Left", StringComparison.Ordinal) ? -1 : 1,
            corner.StartsWith("Top", StringComparison.Ordinal) ? -1 : 1,
            available);
        // The page keeps still while the picture changes size under the hand. WPF's scroll
        // presenter remembers the offset last asked for, even past the page's end (End asks for
        // infinity), and keeps the page there as the content grows: at the end of a note the page
        // would follow the growing picture. Asking for the offset it shows now ends that.
        NotePageScrollViewer.ScrollToVerticalOffset(NotePageScrollViewer.VerticalOffset);
    }

    /// <summary>
    /// The pointer in screen coordinates (DIPs): no scrolling, layout or flow direction moves it
    /// (tests stand in for a moving mouse).
    /// </summary>
    internal static Func<Visual, Point> ScreenPointer { get; set; } = visual =>
    {
        var screen = visual is UIElement element ? element.PointToScreen(Mouse.GetPosition(element)) : default;
        return PresentationSource.FromVisual(visual)?.CompositionTarget is { } target ? target.TransformFromDevice.Transform(screen) : screen;
    };

    private void ImageResizeThumb_OnDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_imageResizeSession is not { } session)
        {
            return;
        }

        // The pointer, not the thumb: the thumb moves with the corner it resizes.
        var pointer = ScreenPointer(this);
        var horizontalChange = (pointer.X - session.StartPointer.X) * session.HorizontalSign;
        var verticalChange = (pointer.Y - session.StartPointer.Y) * session.VerticalSign;
        session.State.TryUpdate(
            horizontalChange,
            verticalChange,
            session.Image.AspectRatio,
            proposedWidth => session.Image.SetResizePreview(proposedWidth));
    }

    private async void ImageResizeThumb_OnDragCompleted(
        object sender,
        DragCompletedEventArgs e)
    {
        if (_imageResizeSession is not { } session)
        {
            return;
        }

        _imageResizeSession = null;
        if (sender is Thumb thumb && thumb.IsMouseCaptured)
        {
            thumb.ReleaseMouseCapture();
        }

        try
        {
            // A press that never moved the corner changes nothing (no undo step, no new size).
            if (!e.Canceled
                && DataContext is NotesToolViewModel viewModel
                && session.State.TryComplete(out var finalWidth)
                && Math.Abs(finalWidth - session.State.OriginalWidth) >= 0.5)
            {
                await viewModel.CommitImageResizeAsync(
                    session.Image,
                    finalWidth,
                    session.Available);
            }
        }
        finally
        {
            session.Image.SetResizePreview(null);
        }
    }

    private void ImageCopyMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel
            && GetContextImage(sender) is { } image)
        {
            viewModel.SelectImage(image);
            CopySelectedImage(viewModel);
        }
    }

    private async void ImageCutMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel
            && GetContextImage(sender) is { } image)
        {
            viewModel.SelectImage(image);
            Focus();
            if (CopySelectedImage(viewModel))
            {
                await viewModel.DeleteSelectedImageAsync();
            }
        }
    }

    private async void ImageDeleteMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is NotesToolViewModel viewModel
            && GetContextImage(sender) is { } image)
        {
            viewModel.SelectImage(image);
            Focus();
            await viewModel.DeleteSelectedImageAsync();
        }
    }

    private void NotesToolView_OnPreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = GetSupportedDroppedImage(e.Data) is null
            ? DragDropEffects.None
            : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void NotesToolView_OnPreviewDrop(object sender, DragEventArgs e)
    {
        var sourcePath = GetSupportedDroppedImage(e.Data);
        if (sourcePath is null
            || DataContext is not NotesToolViewModel viewModel
            || viewModel.ActiveBlocks.Count == 0)
        {
            return;
        }

        var source = e.OriginalSource as DependencyObject;
        var target = FindDataContext<NoteBlock>(source)
            ?? viewModel.ActiveBlocks[^1];
        int? textPosition = null;
        if (target is TextNoteBlock
            && FindTextBlockEditor(source) is { } dropEditor && dropEditor is INoteTextEditor textBox)
        {
            var point = e.GetPosition(dropEditor);
            var characterIndex = textBox.GetCharacterIndexFromPoint(point, true);
            textPosition = characterIndex < 0 ? textBox.Text.Length : characterIndex;
        }

        try
        {
            var next = await viewModel.InsertImageFileAsync(
                target,
                textPosition,
                sourcePath,
                GetAvailableImageWidth());
            FocusTextBlock(next);
            e.Effects = DragDropEffects.Copy;
        }
        catch (IOException)
        {
            e.Effects = DragDropEffects.None;
        }
        catch (NotSupportedException)
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void RenameMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextNote(sender) is { } note
            && DataContext is NotesToolViewModel viewModel)
        {
            viewModel.BeginRenameCommand.Execute(note);
        }
    }

    private void DeleteMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextNote(sender) is { } note
            && DataContext is NotesToolViewModel viewModel)
        {
            viewModel.DeleteNoteCommand.Execute(note);
        }
    }

    private void ExportPdfMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextNote(sender) is { } note
            && DataContext is NotesToolViewModel viewModel)
        {
            viewModel.ExportNotePdfCommand.Execute(note);
        }
    }

    private void ExportWordMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextNote(sender) is { } note
            && DataContext is NotesToolViewModel viewModel)
        {
            viewModel.ExportNoteWordCommand.Execute(note);
        }
    }
    private void ExportMarkdownMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (GetContextNote(sender) is { } note
            && DataContext is NotesToolViewModel viewModel)
        {
            viewModel.ExportNoteMarkdownCommand.Execute(note);
        }
    }


    private void NoteActionsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
            e.Handled = true;
        }
    }

    private Button? _openNoteMenuButton;

    private void NoteActionsMenu_OnOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { PlacementTarget: Button button })
        {
            return;
        }

        if (_openNoteMenuButton is not null && !ReferenceEquals(_openNoteMenuButton, button))
        {
            InteractionState.SetIsSelected(_openNoteMenuButton, false);
        }

        _openNoteMenuButton = button;
        InteractionState.SetIsSelected(button, true);
    }

    private void NoteActionsMenu_OnClosed(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu { PlacementTarget: Button button }
            && ReferenceEquals(_openNoteMenuButton, button))
        {
            InteractionState.SetIsSelected(button, false);
            _openNoteMenuButton = null;
        }
    }

    private void RenameTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not NotesToolViewModel viewModel)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (sender is TextBox editor) GroupedTextHistory.CloseGroup(editor);
            viewModel.SaveRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            viewModel.CancelRenameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void RenameTextBox_OnLostKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        if (!IsToolbarFocus(e.NewFocus)
            && DataContext is NotesToolViewModel viewModel
            && viewModel.RenamingNote is not null)
        {
            viewModel.CancelRenameCommand.Execute(null);
        }
    }

    private void RenameTextBox_OnIsVisibleChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        if (IsDockTransitionCaptured) return;
        if (sender is TextBox editor) GroupedTextHistory.Reset(editor);
        if (e.NewValue is not true || sender is not TextBox textBox)
        {
            return;
        }

        textBox.Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                textBox.Focus();
                textBox.SelectAll();
            });
    }

    private static NoteDocument? GetContextNote(object sender)
        => NoteMenuContextResolver.Resolve(sender as MenuItem);

    private static ImageNoteBlock? GetContextImage(object sender)
    {
        if (sender is not MenuItem menuItem)
        {
            return null;
        }

        return menuItem.DataContext as ImageNoteBlock
            ?? ((menuItem.Parent as ContextMenu)?.PlacementTarget as FrameworkElement)
                ?.DataContext as ImageNoteBlock;
    }

    private static TextBoxBase? GetContextTextBox(object sender) =>
        GetContextMenu(sender)?.PlacementTarget as TextBoxBase;

    private static TextNoteBlock? GetContextTextBlock(object sender) =>
        GetContextTextBox(sender)?.DataContext as TextNoteBlock;

    private static Border? GetInsertionZone(object sender) =>
        GetContextMenu(sender)?.PlacementTarget as Border;

    private static Border? FindInsertionZone(DependencyObject? source)
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is Border { Name: "InsertionZone" or "TrailingInsertionZone" } zone)
            {
                return zone;
            }
        }

        return null;
    }

    private static ContextMenu? GetContextMenu(object sender) =>
        sender is MenuItem menuItem
            ? ItemsControl.ItemsControlFromItemContainer(menuItem) as ContextMenu
                ?? menuItem.Parent as ContextMenu
            : null;

    private static bool CopySelectedImage(NotesToolViewModel viewModel)
    {
        var path = viewModel.SelectedImageBlock?.AssetPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            var image = decoder.Frames[0];
            image.Freeze();
            Clipboard.SetImage(image);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or NotSupportedException
            or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static byte[]? GetClipboardPngBytes()
    {
        var image = Clipboard.GetImage();
        if (image is null)
        {
            return null;
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private double GetAvailableImageWidth() =>
        Math.Max(
            NotesToolViewModel.MinimumImageWidth,
            NoteBlocksItemsControl.ActualWidth - 32);

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // A title being typed waits out a dock move (the panel is hidden and shown again), but a
        // real close, or another tool, ends it as it always has: reopening shows no stale editor.
        if (e.NewValue is false && !IsDockTransitionCaptured) CancelUnfinishedRenames();
        if (e.NewValue is not true || _hasShownOnce) return;
        _hasShownOnce = true;
        // Preserve the existing fresh-view editing default. Subsequent shows of
        // this same live view must leave its caret and reading position alone.
        FocusTextBlock((DataContext as NotesToolViewModel)?.ActiveBlocks
            .OfType<TextNoteBlock>().LastOrDefault());
    }

    internal void CancelUnfinishedRenames()
    {
        CancelImageRename();
        if (DataContext is NotesToolViewModel { RenamingNote: not null } viewModel)
            viewModel.CancelRenameCommand.Execute(null);
    }

    private void FocusTextBlock(TextNoteBlock? block)
    {
        if (block is null)
        {
            return;
        }

        _scrollPosition.Cancel();
        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                var editor = TextBlockEditors().FirstOrDefault(item => Equals(item.Tag, block.Id));
                if (editor is null)
                {
                    return;
                }

                FocusTextEditor(editor, ((INoteTextEditor)editor).Text.Length);
            });
    }

    private void FocusLinkListBlock(LinkListNoteBlock block)
    {
        _scrollPosition.Cancel();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            var control = FindDescendants<FrameworkElement>(NoteBlocksItemsControl)
                .OfType<LinkListBlockControl>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, block));
            control?.FocusDraft();
        });
    }

    private static void FocusTextEditor(TextBoxBase editor, int caretIndex)
    {
        editor.Focus();
        if (editor is INoteTextEditor text) text.CaretIndex = Math.Clamp(caretIndex, 0, text.Text.Length);
    }

    private static string? GetSupportedDroppedImage(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop)
            || data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return null;
        }

        return paths.FirstOrDefault(path => IsSupportedImageExtension(
            Path.GetExtension(path)));
    }

    private static bool IsSupportedImageExtension(string extension) =>
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);

    private static T? FindDataContext<T>(DependencyObject? source)
        where T : class
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is FrameworkElement { DataContext: T value })
            {
                return value;
            }
        }

        return null;
    }

    private static T? FindAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is T value)
            {
                return value;
            }
        }

        return null;
    }

    private static DependencyObject? GetParent(DependencyObject current) =>
        current is FrameworkContentElement contentElement
            ? contentElement.Parent
            : VisualTreeHelper.GetParent(current);

    private static IEnumerable<DependencyObject> FindDescendants<FrameworkElement>(
        DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in FindDescendants<FrameworkElement>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed record ImageResizeSession(
        ImageNoteBlock Image,
        NotesImageResizeState State,
        Point StartPointer,
        int HorizontalSign,
        int VerticalSign,
        double Available);
}
