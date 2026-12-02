using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.SharedUi.Direction;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Controls.NoteTable;

/// <summary>
/// A <see cref="TableNoteBlock"/> on the Notes paper: a grid of cells, each the Notes text editor
/// (<see cref="NoteRichTextEditor"/>) bound to that cell, so a cell is typed, formatted, given
/// formulas and undone exactly like a paragraph. Columns share the page width (wider for longer
/// content, measured once when the table is shown, so typing never reflows the columns); a
/// table whose columns cannot fit scrolls sideways instead of squeezing or clipping. Columns
/// run in the table's reading direction: a Hebrew table's first column is on the right.
///
/// Structure is changed from a small actions button over the table's corner (shown while the
/// pointer is over the table, a cell has the keyboard, or its menu is open) and from a cell's
/// context menu; both are floating overlays that never move the page. Tab and Shift+Tab move
/// between cells (Tab in the last cell adds a row), Up and Down leave a cell from its first or
/// last line. Every structural change is one Notes undo step (<see cref="NotesToolViewModel.EditTableAsync"/>).
/// </summary>
public sealed class NoteTableControl : Grid
{
    public const string CellEditorName = "TableCellEditor";
    private const double MinimumColumnWidth = 84;
    private const double CellPaddingX = 8;
    private const double CellPaddingY = 4;

    public static readonly DependencyProperty OwnerProperty = DependencyProperty.Register(
        nameof(Owner), typeof(NotesToolViewModel), typeof(NoteTableControl));

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(NoteTableControl),
        new PropertyMetadata(false, (element, _) => ((NoteTableControl)element).ApplyReadOnly()));

    // A cell to focus when the table that replaces this one is shown (after a structural edit).
    private static readonly ConditionalWeakTable<TableNoteBlock, StrongBox<(int Row, int Column, bool AtEnd)>> PendingFocus = new();

    private readonly ScrollViewer _scroller;
    private readonly Grid _cells;
    private readonly Button _actionsButton;
    private readonly List<List<NoteRichTextEditor>> _editors = [];
    private TableNoteBlock? _table;
    private double _minimumTableWidth;

    public NoteTableControl()
    {
        Margin = new Thickness(16, 6, 16, 6);
        Focusable = false;
        _cells = new Grid { SnapsToDevicePixels = true, UseLayoutRounding = true };
        var frame = new Border
        {
            Child = _cells,
            BorderThickness = new Thickness(1, 1, 0, 0),
            SnapsToDevicePixels = true
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "NotesPaperBorder");
        _scroller = new ScrollViewer
        {
            Content = frame,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Padding = new Thickness(0, 0, 0, 0)
        };
        _scroller.SetResourceReference(StyleProperty, "FloatingToolsSharedScrollViewerStyle");
        // Only sideways scrolling belongs to the table: the wheel scrolls the page.
        _scroller.PreviewMouseWheel += ForwardWheelToPage;
        _scroller.SizeChanged += (_, _) => FitWidth();
        Children.Add(_scroller);

        _actionsButton = CreateActionsButton();
        Children.Add(_actionsButton);

        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnCellPreviewKeyDown), true);
        DataContextChanged += (_, e) => Show(e.NewValue as TableNoteBlock);
        MouseEnter += (_, _) => UpdateActionsVisibility();
        MouseLeave += (_, _) => UpdateActionsVisibility();
        IsKeyboardFocusWithinChanged += (_, _) => UpdateActionsVisibility();
        UpdateActionsVisibility();
    }

    public NotesToolViewModel? Owner
    {
        get => (NotesToolViewModel?)GetValue(OwnerProperty);
        set => SetValue(OwnerProperty, value);
    }

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>The table shown.</summary>
    public TableNoteBlock? Table => _table;

    /// <summary>The editor of a cell, or null.</summary>
    public NoteRichTextEditor? EditorAt(int row, int column) =>
        row >= 0 && row < _editors.Count && column >= 0 && column < _editors[row].Count ? _editors[row][column] : null;

    /// <summary>Whether the table scrolls sideways (its columns do not fit the page).</summary>
    public bool ScrollsHorizontally => _scroller.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled;

    /// <summary>The actions button over the table's corner.</summary>
    public Button ActionsButton => _actionsButton;

    /// <summary>Moves the keyboard into a cell (at its end, or its start).</summary>
    public bool FocusCell(int row, int column, bool atEnd = true)
    {
        if (EditorAt(row, column) is not { } editor) return false;
        editor.Focus();
        editor.CaretPosition = atEnd ? editor.Document.ContentEnd : editor.Document.ContentStart;
        return editor.IsKeyboardFocusWithin;
    }

    // ------------------------------------------------------------------ building

    private void Show(TableNoteBlock? table)
    {
        _table = table;
        _cells.Children.Clear();
        _cells.RowDefinitions.Clear();
        _cells.ColumnDefinitions.Clear();
        _editors.Clear();
        if (table is null || table.Rows.Count == 0) return;

        var columns = table.ColumnCount;
        foreach (var weight in ColumnWeights(table, columns))
            _cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star), MinWidth = MinimumColumnWidth });
        _minimumTableWidth = columns * MinimumColumnWidth + 1;

        // Columns run in the table's reading direction; each cell keeps its own text direction.
        _cells.FlowDirection = NoteTables.IsRightToLeft(table) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            _cells.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var isHeader = rowIndex == 0 && table.HasHeaderRow;
            var rowEditors = new List<NoteRichTextEditor>();
            for (var column = 0; column < columns; column++)
            {
                var cell = table.Rows[rowIndex].Cells[column];
                var editor = CreateCellEditor(cell, isHeader);
                var border = new Border
                {
                    Child = editor,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    SnapsToDevicePixels = true
                };
                border.SetResourceReference(Border.BorderBrushProperty, "NotesPaperBorder");
                if (isHeader) border.SetResourceReference(Border.BackgroundProperty, "NotesPaperControlHover");
                SetRow(border, rowIndex);
                SetColumn(border, column);
                _cells.Children.Add(border);
                rowEditors.Add(editor);
            }

            _editors.Add(rowEditors);
        }

        ApplyReadOnly();
        FitWidth();
        if (PendingFocus.TryGetValue(table, out var pending))
        {
            PendingFocus.Remove(table);
            var (row, column, atEnd) = pending.Value;
            // A replaced table usually gets a new container: focus once it is in the tree.
            void FocusWhenShown() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (ReferenceEquals(_table, table)) FocusCell(row, column, atEnd);
            });
            if (IsLoaded) FocusWhenShown();
            else
            {
                void OnLoaded(object sender, RoutedEventArgs e)
                {
                    Loaded -= OnLoaded;
                    FocusWhenShown();
                }

                Loaded += OnLoaded;
            }
        }
    }

    private NoteRichTextEditor CreateCellEditor(TextNoteBlock cell, bool isHeader)
    {
        var editor = new NoteRichTextEditor
        {
            Name = CellEditorName,
            Padding = new Thickness(CellPaddingX, CellPaddingY, CellPaddingX, CellPaddingY),
            MinHeight = 28,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FocusVisualStyle = null,
            IsInactiveSelectionHighlightEnabled = true,
            SelectionOpacity = 0.65,
            FlowDirection = FlowDirection.LeftToRight, // the cell's paragraphs set their own direction
            FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal,
            DataContext = cell
        };
        editor.SetResourceReference(Control.ForegroundProperty, "NotesPaperInk");
        editor.SetResourceReference(TextBoxBase.CaretBrushProperty, "NotesPaperInk");
        editor.SetResourceReference(TextBoxBase.SelectionBrushProperty, "NotesTextSelectionBrush");
        var defaults = NotesTextDefaults.Shared;
        editor.SetBinding(Control.FontFamilyProperty, new Binding(nameof(NotesTextDefaults.FontFamily)) { Source = defaults });
        editor.SetBinding(Control.FontSizeProperty, new Binding(nameof(NotesTextDefaults.FontSize)) { Source = defaults });
        editor.SetBinding(NoteRichTextEditor.FormulaBaseFontSizeProperty, new Binding(nameof(NotesTextDefaults.FontSize)) { Source = defaults });
        editor.SetBinding(NoteRichTextEditor.DefaultParagraphAlignmentProperty, new Binding(nameof(NotesTextDefaults.Alignment)) { Source = defaults });
        System.Windows.Automation.AutomationProperties.SetName(editor, isHeader ? "Table header cell" : "Table cell");
        editor.ContextMenuOpening += OnCellContextMenuOpening;
        editor.ContextMenu = new ContextMenu(); // replaced when it opens (see OnCellContextMenuOpening)
        return editor;
    }

    // Longer content gets a wider column (measured once, so typing never moves the columns).
    private static IEnumerable<double> ColumnWeights(TableNoteBlock table, int columns)
    {
        for (var column = 0; column < columns; column++)
        {
            var longest = table.Rows.Max(row => column < row.Cells.Count ? NoteTables.CellPlainText(row.Cells[column]).Length : 0);
            yield return Math.Clamp(Math.Sqrt(Math.Max(longest, 1)), 2, 7);
        }
    }

    private void FitWidth()
    {
        var available = _scroller.ActualWidth;
        if (available <= 0 || _scroller.Content is not FrameworkElement frame) return;
        var scrolls = _minimumTableWidth > available + 0.5;
        _scroller.HorizontalScrollBarVisibility = scrolls ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        frame.Width = scrolls ? _minimumTableWidth : double.NaN;
    }

    private void ApplyReadOnly()
    {
        foreach (var editor in _editors.SelectMany(row => row)) editor.IsReadOnly = IsReadOnly;
        UpdateActionsVisibility();
    }

    private void ForwardWheelToPage(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this });
    }

    // ------------------------------------------------------------------ actions

    private Button CreateActionsButton()
    {
        var glyph = new Path
        {
            Data = Geometry.Parse("M 2,7 L 2.01,7 M 7,7 L 7.01,7 M 12,7 L 12.01,7"),
            StrokeThickness = 2.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 14,
            Height = 14
        };
        glyph.SetResourceReference(Shape.StrokeProperty, "NotesPaperMutedInk");
        var button = new Button
        {
            Content = glyph,
            Width = 26,
            Height = 20,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            // Over the table's top edge, so it takes no space of its own.
            Margin = new Thickness(0, -10, 6, 0),
            ToolTip = "Table actions",
            Cursor = Cursors.Hand,
            Focusable = true
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "Table actions");
        button.SetResourceReference(StyleProperty, "NotesTableActionsButtonStyle");
        button.Click += (_, e) =>
        {
            e.Handled = true;
            OpenMenu(button, FocusedCell());
        };
        return button;
    }

    private void UpdateActionsVisibility()
    {
        var show = _table is not null && !IsReadOnly
            && (IsMouseOver || IsKeyboardFocusWithin || InteractionState.GetIsMenuOpen(_actionsButton));
        _actionsButton.Opacity = show ? 1 : 0;
        _actionsButton.IsHitTestVisible = show;
    }

    private (int Row, int Column)? FocusedCell()
    {
        for (var row = 0; row < _editors.Count; row++)
        for (var column = 0; column < _editors[row].Count; column++)
            if (_editors[row][column].IsKeyboardFocusWithin) return (row, column);
        return null;
    }

    private (int Row, int Column)? CellOf(object? source)
    {
        for (var row = 0; row < _editors.Count; row++)
        for (var column = 0; column < _editors[row].Count; column++)
            if (ReferenceEquals(_editors[row][column], source)) return (row, column);
        return null;
    }

    private void OnCellContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not NoteRichTextEditor editor || CellOf(editor) is not { } cell) return;
        editor.ContextMenu = BuildMenu(cell, editor);
        editor.ContextMenu.PlacementTarget = editor;
    }

    private void OpenMenu(FrameworkElement origin, (int Row, int Column)? cell)
    {
        var menu = BuildMenu(cell ?? (0, 0), null);
        menu.Closed += (_, _) => UpdateActionsVisibility();
        AnchoredMenu.Open(menu, origin);
        UpdateActionsVisibility();
    }

    /// <summary>The table's commands for <paramref name="cell"/>; with a cell editor, its clipboard commands first.</summary>
    private ContextMenu BuildMenu((int Row, int Column) cell, NoteRichTextEditor? editor)
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(StyleProperty, "NotesContextMenuStyle");
        var (row, column) = cell;
        var editable = !IsReadOnly && _table is not null;
        if (editor is not null)
        {
            menu.Items.Add(CommandItem("Cut", ApplicationCommands.Cut, editor));
            menu.Items.Add(CommandItem("Copy", ApplicationCommands.Copy, editor));
            menu.Items.Add(CommandItem("Paste", ApplicationCommands.Paste, editor));
            menu.Items.Add(Separator());
        }

        if (editable)
        {
            var table = _table!;
            menu.Items.Add(ActionItem("Insert row above", () => EditAsync(t => NoteTables.InsertRow(t, row), (row, column)),
                NoteTables.FitsLimits(table.Rows.Count + 1, table.ColumnCount)));
            menu.Items.Add(ActionItem("Insert row below", () => EditAsync(t => NoteTables.InsertRow(t, row + 1), (row + 1, column)),
                NoteTables.FitsLimits(table.Rows.Count + 1, table.ColumnCount)));
            menu.Items.Add(ActionItem("Insert column before", () => EditAsync(t => NoteTables.InsertColumn(t, column), (row, column)),
                NoteTables.FitsLimits(table.Rows.Count, table.ColumnCount + 1)));
            menu.Items.Add(ActionItem("Insert column after", () => EditAsync(t => NoteTables.InsertColumn(t, column + 1), (row, column + 1)),
                NoteTables.FitsLimits(table.Rows.Count, table.ColumnCount + 1)));
            menu.Items.Add(Separator());
            menu.Items.Add(ActionItem("Delete row", () => EditAsync(t => NoteTables.RemoveRow(t, row), (Math.Max(0, Math.Min(row, table.Rows.Count - 2)), column)),
                table.Rows.Count > 1));
            menu.Items.Add(ActionItem("Delete column", () => EditAsync(t => NoteTables.RemoveColumn(t, column), (row, Math.Max(0, Math.Min(column, table.ColumnCount - 2)))),
                table.ColumnCount > 1));
            var header = ActionItem("Header row", () => EditAsync(t => NoteTables.WithHeaderRow(t, !t.HasHeaderRow), (row, column)), true);
            header.IsCheckable = true;
            header.IsChecked = table.HasHeaderRow;
            menu.Items.Add(header);
            menu.Items.Add(Separator());
        }

        menu.Items.Add(ActionItem("Copy table", CopyTable, _table is not null));
        if (editable) menu.Items.Add(ActionItem("Delete table", DeleteTableAsync, true));
        return menu;
    }

    private MenuItem ActionItem(string header, Func<Task> action, bool enabled)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.SetResourceReference(StyleProperty, "NotesActionMenuItemStyle");
        item.Click += async (_, e) =>
        {
            e.Handled = true;
            await action();
        };
        return item;
    }

    private MenuItem ActionItem(string header, Action action, bool enabled) =>
        ActionItem(header, () =>
        {
            action();
            return Task.CompletedTask;
        }, enabled);

    private static MenuItem CommandItem(string header, ICommand command, IInputElement target)
    {
        var item = new MenuItem { Header = header, Command = command, CommandTarget = target };
        item.SetResourceReference(StyleProperty, "NotesActionMenuItemStyle");
        return item;
    }

    private static Separator Separator()
    {
        var separator = new Separator { Margin = new Thickness(8, 3, 8, 3) };
        separator.SetResourceReference(BackgroundProperty, "NotesPaperBorder");
        return separator;
    }

    /// <summary>Applies a structural edit; the keyboard returns to <paramref name="focus"/> in the new table.</summary>
    internal async Task<bool> EditAsync(Func<TableNoteBlock, TableNoteBlock> edit, (int Row, int Column) focus)
    {
        if (Owner is not { } owner || _table is not { } table || IsReadOnly) return false;
        var replacement = edit(table);
        if (ReferenceEquals(replacement, table)) return false;
        PendingFocus.AddOrUpdate(replacement, new StrongBox<(int, int, bool)>((focus.Row, focus.Column, false)));
        var result = await owner.EditTableAsync(table, _ => replacement);
        if (!ReferenceEquals(result, replacement)) PendingFocus.Remove(replacement);
        return ReferenceEquals(result, replacement);
    }

    private async Task DeleteTableAsync()
    {
        if (Owner is not { } owner || _table is not { } table || IsReadOnly) return;
        var page = FindPageFocusTarget();
        if (await owner.DeleteTableAsync(table) && page is not null)
        {
            page.Focusable = true;
            Keyboard.Focus(page); // Ctrl+Z (document undo) brings the table back
        }
    }

    private FrameworkElement? FindPageFocusTarget()
    {
        DependencyObject? current = this;
        while (current is not null)
        {
            if (current is UserControl control) return control;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void CopyTable()
    {
        if (_table is not { } table) return;
        var text = NoteTables.TabSeparatedText(table);
        NoteRichTextEditor.ClipboardRetry(() => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true));
    }

    // ------------------------------------------------------------------ keys

    /// <summary>The modifier keys held (tests stand in for Shift).</summary>
    internal static Func<ModifierKeys> Modifiers { get; set; } = () => Keyboard.Modifiers;

    private async void OnCellPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || _table is null || CellOf(FindEditor(e.OriginalSource)) is not { } cell) return;
        var (row, column) = cell;
        var columns = _table.ColumnCount;
        var modifiers = Modifiers();
        if (e.Key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
            var forward = modifiers == ModifierKeys.None;
            var index = row * columns + column + (forward ? 1 : -1);
            if (index >= 0 && index < _table.Rows.Count * columns)
            {
                FocusCell(index / columns, index % columns, atEnd: true);
                SelectAll(index / columns, index % columns);
            }
            else if (forward && !IsReadOnly)
                await EditAsync(t => NoteTables.InsertRow(t, t.Rows.Count), (_table.Rows.Count, 0)); // Tab in the last cell: a new row
            return;
        }

        if (modifiers != ModifierKeys.None || EditorAt(row, column) is not { } editor) return;
        if (e.Key == Key.Up && row > 0 && IsOnEdgeLine(editor, up: true))
        {
            e.Handled = true;
            FocusCell(row - 1, column, atEnd: true);
        }
        else if (e.Key == Key.Down && row < _table.Rows.Count - 1 && IsOnEdgeLine(editor, up: false))
        {
            e.Handled = true;
            FocusCell(row + 1, column, atEnd: false);
        }
    }

    private void SelectAll(int row, int column)
    {
        if (EditorAt(row, column) is { } editor) editor.SelectAll();
    }

    private static NoteRichTextEditor? FindEditor(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null and not NoteTableControl)
        {
            if (current is NoteRichTextEditor editor) return editor;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    // The caret is on the first (or last) line of the cell: there is no line above (below) it.
    private static bool IsOnEdgeLine(NoteRichTextEditor editor, bool up)
    {
        var caret = editor.CaretPosition;
        var lineStart = caret.GetLineStartPosition(0);
        if (lineStart is null) return true;
        var neighbour = caret.GetLineStartPosition(up ? -1 : 1, out var moved);
        return neighbour is null || moved == 0;
    }
}
