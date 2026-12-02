using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Controls.NoteTable;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.SharedUi.Controls;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Views;

namespace FloatingTools.Tests.Notes.Tables;

/// <summary>
/// Tables inside the real Notes view: one rich editor per cell bound to that cell, Tab and
/// arrows between cells, structural edits (one undo step each, Ctrl+Z from a cell), delete and
/// restore, insertion from the menus, the width (sideways scrolling only when the columns do
/// not fit), direction, and no editors kept alive after a table is replaced.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteTableViewTests
{
    private static TableNoteBlock Sample(int rows = 3, int columns = 3) =>
        NoteTables.FromCells(Enumerable.Range(0, rows).Select(row =>
            Enumerable.Range(0, columns).Select(column => new TextNoteBlock { Text = $"r{row}c{column}" })), headerRow: true);

    [Fact]
    public void EveryCellIsARichEditorBoundToItsCell_TheHeaderIsSemiBold_TypingEditsTheNote()
        => Run(f =>
        {
            var table = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
            var control = f.Table(table);

            for (var row = 0; row < 3; row++)
            for (var column = 0; column < 3; column++)
            {
                var editor = control.EditorAt(row, column)!;
                Assert.Same(table.Rows[row].Cells[column], editor.DataContext);
                Assert.Equal($"r{row}c{column}", editor.Text);
                Assert.Equal(row == 0 ? FontWeights.SemiBold : FontWeights.Normal, editor.FontWeight);
            }

            Assert.Null(control.EditorAt(3, 0));
            var cell = control.EditorAt(1, 1)!;
            f.FocusEditor(cell);
            cell.CaretIndex = cell.Text.Length;
            f.Type(cell, "!");
            Assert.Equal("r1c1!", table.Rows[1].Cells[1].Text);
            // A cell edit is the note's edit: saved, searchable, titled.
            Assert.Contains("r1c1!", f.Vm.ActiveNote!.Blocks.OfType<TableNoteBlock>().Single().Cells.Select(c => c.Text));
            Assert.Contains(NoteTextSearch.TextBlocks(f.Vm.ActiveBlocks), block => block.Text == "r1c1!");
        }, new TextNoteBlock { Text = "before" }, Sample(), new TextNoteBlock { Text = "after" });

    [Fact]
    public void TabAndShiftTab_MoveBetweenCells_TabInTheLastCellAddsARow()
        => Run(f =>
        {
            var control = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            Assert.True(control.FocusCell(0, 0));
            f.Drain();

            f.Key(control.EditorAt(0, 0)!, Key.Tab);
            Assert.True(control.EditorAt(0, 1)!.IsKeyboardFocusWithin);
            Assert.Equal("r0c1", control.EditorAt(0, 1)!.Selection.Text.TrimEnd()); // its content selected, like other tables

            f.Key(control.EditorAt(0, 1)!, Key.Tab);
            f.Key(control.EditorAt(0, 2)!, Key.Tab);
            Assert.True(control.EditorAt(1, 0)!.IsKeyboardFocusWithin); // wraps to the next row

            Assert.True(control.FocusCell(2, 2));
            f.Drain();
            f.Key(control.EditorAt(2, 2)!, Key.Tab);
            var grown = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
            Assert.Equal(4, grown.Rows.Count);
            var replaced = f.Table(grown);
            Assert.True(f.WaitFor(() => replaced.EditorAt(3, 0)!.IsKeyboardFocusWithin), "the keyboard is in the new row");

            // Down at the last line goes to the cell below; Up back.
            Assert.True(replaced.FocusCell(1, 1));
            f.Drain();
            f.Key(replaced.EditorAt(1, 1)!, Key.Down);
            Assert.True(replaced.EditorAt(2, 1)!.IsKeyboardFocusWithin);
            f.Key(replaced.EditorAt(2, 1)!, Key.Up);
            Assert.True(replaced.EditorAt(1, 1)!.IsKeyboardFocusWithin);
        }, Sample());

    [Fact]
    public void AStructuralEdit_IsOneUndoStep_CtrlZInACellUndoesIt_TypingFirstUndoesTheTyping()
        => Run(f =>
        {
            var control = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            Assert.True(control.FocusCell(1, 1));
            f.Drain();

            Assert.True(f.Await(control.EditAsync(t => NoteTables.InsertColumn(t, 2), (1, 2))));
            var wider = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
            Assert.Equal(4, wider.ColumnCount);
            var widerControl = f.Table(wider);
            Assert.True(f.WaitFor(() => widerControl.EditorAt(1, 2)!.IsKeyboardFocusWithin), "the keyboard follows the edit into the new table");

            // In a cell with no typing since the edit, Ctrl+Z is the document's: the column goes.
            Assert.Equal(NotesHistoryAction.DocumentUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.Await(f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo));
            var restored = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
            Assert.Equal(3, restored.ColumnCount);
            Assert.Equal(["r0c0", "r0c1", "r0c2"], restored.Rows[0].Cells.Select(cell => cell.Text));
            f.Await(f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentRedo));
            Assert.Equal(4, f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single().ColumnCount);

            // After typing in a cell, Ctrl+Z belongs to that cell's text first.
            var again = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            var cell = again.EditorAt(2, 0)!;
            f.FocusEditor(cell);
            cell.CaretIndex = cell.Text.Length;
            f.Type(cell, "x");
            Assert.Equal(NotesHistoryAction.NativeUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
        }, Sample());

    [Fact]
    public void DeleteTable_FromItsMenu_RemovesItAsOneStep_UndoBringsItBackWithItsCells()
        => Run(f =>
        {
            var table = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
            var control = f.Table(table);
            Assert.True(control.FocusCell(1, 0));
            f.Drain();

            var menu = f.OpenActionsMenu(control);
            Assert.Equal(
                ["Insert row above", "Insert row below", "Insert column before", "Insert column after", "Delete row", "Delete column", "Header row", "Copy table", "Delete table"],
                menu.Items.OfType<MenuItem>().Select(item => (string)item.Header));
            Assert.True(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Header row")).IsChecked);
            f.Click(menu, "Delete table");

            Assert.Empty(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            Assert.Equal(["before\nafter"], f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Select(block => block.Text)); // two lines, as before the table came
            Assert.Equal(NotesHistoryAction.DocumentUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.Await(f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo));

            var back = Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            Assert.Equal(1, f.Vm.ActiveBlocks.IndexOf(back));
            Assert.Equal(table.Cells.Select(cell => cell.Text), back.Cells.Select(cell => cell.Text));
            Assert.Equal("r2c2", f.Table(back).EditorAt(2, 2)!.Text);
        }, new TextNoteBlock { Text = "before" }, Sample(), new TextNoteBlock { Text = "after" });

    [Fact]
    public void TheActionsButton_ShowsForTheFocusedTable_StaysActiveWhileItsMenuIsOpen_TakesNoSpace()
        => Run(f =>
        {
            var control = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            var button = control.ActionsButton;
            var height = control.ActualHeight;
            Assert.Equal(0, button.Opacity);
            Assert.False(button.IsHitTestVisible);

            Assert.True(control.FocusCell(0, 0));
            f.Drain();
            Assert.Equal(1, button.Opacity);

            var menu = f.OpenActionsMenu(control);
            Assert.True(InteractionState.GetIsMenuOpen(button));
            Assert.Same(button, menu.PlacementTarget);
            Assert.Equal(height, control.ActualHeight); // an overlay: nothing moves
            menu.IsOpen = false;
            // Closed comes when the popup has faded out.
            Assert.True(f.WaitFor(() => !InteractionState.GetIsMenuOpen(button)), "the open state ends with the menu");
        }, Sample());

    [Fact]
    public void InsertTable_FromTheTextMenu_SplitsTheTextAtTheCaret_KeyboardInTheFirstCell()
        => Run(f =>
        {
            var text = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Single();
            var editor = f.Rich.Editor(text);
            f.FocusEditor(editor);
            editor.CaretIndex = "first line\n".Length;

            f.Rich.ClickMenu(editor, "Insert table");
            f.Drain();

            var blocks = f.Vm.ActiveBlocks;
            Assert.Equal(3, blocks.Count);
            var table = Assert.IsType<TableNoteBlock>(blocks[1]);
            Assert.Equal((NoteTables.DefaultRows, NoteTables.DefaultColumns), (table.Rows.Count, table.ColumnCount));
            Assert.True(table.HasHeaderRow);
            Assert.Equal("first line", Assert.IsType<TextNoteBlock>(blocks[0]).Text);
            Assert.Equal("second line", Assert.IsType<TextNoteBlock>(blocks[2]).Text);
            Assert.True(f.Table(table).EditorAt(0, 0)!.IsKeyboardFocusWithin);

            // One undo step takes it out and joins the text again.
            f.Await(f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo));
            Assert.Equal("first line\nsecond line", Assert.IsType<TextNoteBlock>(Assert.Single(f.Vm.ActiveBlocks)).Text);
        }, new TextNoteBlock { Text = "first line\nsecond line" });

    [Fact]
    public void AnInsertedTable_AfterAnImage_FromTheInsertionMenu()
        => Run(f =>
        {
            var image = f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
            var table = f.Await(f.View.InsertTableAsync(new NotesImageInsertionTarget.AfterBlock(image)));

            Assert.NotNull(table);
            Assert.Equal(f.Vm.ActiveBlocks.IndexOf(image) + 1, f.Vm.ActiveBlocks.IndexOf(table!));
            Assert.True(f.Table(table!).EditorAt(0, 0)!.IsKeyboardFocusWithin);
        }, new TextNoteBlock { Text = "text" }, NotesRichEditorViewTests.Image(), new TextNoteBlock { Text = "more" });

    [Theory]
    [InlineData(2, false)]
    [InlineData(8, true)]
    public void ColumnsThatDoNotFit_ScrollSideways_OthersFillTheWidth(int columns, bool scrolls)
        => Run(f =>
        {
            var control = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            Assert.Equal(scrolls, control.ScrollsHorizontally);
            // Never wider than the page: the table's own frame scrolls, the page does not.
            Assert.True(control.ActualWidth <= f.Rich.Scroll.ViewportWidth + 0.5, $"{control.ActualWidth} > {f.Rich.Scroll.ViewportWidth}");
            Assert.Equal(0, f.Rich.Scroll.ExtentWidth - f.Rich.Scroll.ViewportWidth, 1);
        }, Sample(2, columns));

    [Fact]
    public void AHebrewTable_RunsRightToLeft_ItsColumnsInReadingOrder()
        => Run(f =>
        {
            var control = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            var first = control.EditorAt(0, 0)!;
            var second = control.EditorAt(0, 1)!;
            var firstX = first.TranslatePoint(new Point(first.ActualWidth / 2, 0), control).X;
            var secondX = second.TranslatePoint(new Point(second.ActualWidth / 2, 0), control).X;
            Assert.True(firstX > secondX, $"the first column is on the right ({firstX} vs {secondX})");
        }, NoteTables.FromCells([[new TextNoteBlock { Text = "שם" }, new TextNoteBlock { Text = "ערך" }], [new TextNoteBlock { Text = "שטח" }, new TextNoteBlock { Text = "3" }]], headerRow: true));

    [Fact]
    public void ReplacedTables_DoNotKeepTheirEditorsAlive()
        => Run(f =>
        {
            var editors = EditAndCollect(f);
            f.Drain();
            for (var attempt = 0; attempt < 3 && editors.Any(reference => reference.IsAlive); attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                f.Drain();
            }

            Assert.True(editors.All(reference => !reference.IsAlive),
                $"{editors.Count(reference => reference.IsAlive)} of {editors.Count} replaced cell editors still alive");
        }, Sample());

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> EditAndCollect(Fixture f)
    {
        var editors = new List<WeakReference>();
        for (var step = 0; step < 4; step++)
        {
            var control = f.Table(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single());
            editors.AddRange(Enumerable.Range(0, 3).Select(column => new WeakReference(control.EditorAt(0, column)!)));
            Assert.True(f.Await(control.EditAsync(t => NoteTables.InsertRow(t, 1), (1, 0))));
            f.Await(f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo));
        }

        return editors;
    }

    // ------------------------------------------------------------------ fixture

    private static void Run(Action<Fixture> test, params NoteBlock[] blocks) =>
        WpfTestApplication.Run(() =>
        {
            using var rich = new NotesRichEditorViewTests.Fixture(blocks, true, 420);
            test(new Fixture(rich));
        });

    private sealed class Fixture(NotesRichEditorViewTests.Fixture rich)
    {
        internal NotesRichEditorViewTests.Fixture Rich { get; } = rich;
        internal NotesToolViewModel Vm => Rich.Vm;
        internal App.Views.NotesToolView View => Rich.View;

        internal NoteTableControl Table(TableNoteBlock table)
        {
            Drain();
            return View.FindTableControl(table) ?? throw new InvalidOperationException("the table is not shown");
        }

        internal void FocusEditor(NoteRichTextEditor editor) => Rich.FocusEditor(editor);
        internal void Type(IInputElement element, string text) => Rich.Type(element, text);
        internal void Key(NoteRichTextEditor editor, Key key) => Rich.Key(editor, key);
        internal void Drain() => Rich.Drain();

        internal T Await<T>(Task<T> task)
        {
            Wait(task);
            return task.Result;
        }

        internal void Await(Task task) => Wait(task);

        /// <summary>Runs the dispatcher (rendering, animations) until <paramref name="condition"/> holds, for at most two seconds.</summary>
        internal bool WaitFor(Func<bool> condition)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(2))
            {
                var frame = new DispatcherFrame();
                var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                tick.Tick += (_, _) =>
                {
                    tick.Stop();
                    frame.Continue = false;
                };
                tick.Start();
                Dispatcher.PushFrame(frame);
            }

            return condition();
        }

        private void Wait(Task task)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false)), TaskScheduler.Default);
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timeout.Tick += (_, _) => frame.Continue = false;
            timeout.Start();
            if (!task.IsCompleted) Dispatcher.PushFrame(frame);
            timeout.Stop();
            Assert.True(task.IsCompleted, "the operation finished");
            task.GetAwaiter().GetResult();
            Drain();
            Drain();
        }

        /// <summary>Clicks the actions button and returns the menu it opened (a real popup).</summary>
        internal ContextMenu OpenActionsMenu(NoteTableControl control)
        {
            control.ActionsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Drain();
            var menu = PresentationSource.CurrentSources.OfType<PresentationSource>()
                .Where(source => source.CheckAccess()).Select(source => source.RootVisual).OfType<Visual>()
                .SelectMany(root => Descendants(root).Prepend(root)).OfType<ContextMenu>()
                .SingleOrDefault(candidate => candidate.IsOpen);
            return menu ?? throw new InvalidOperationException("no open menu");
        }

        internal void Click(ContextMenu menu, string header)
        {
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.IsOpen = false;
            Drain();
            Drain();
            Drain();
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var descendant in Descendants(child)) yield return descendant;
            }
        }
    }
}
