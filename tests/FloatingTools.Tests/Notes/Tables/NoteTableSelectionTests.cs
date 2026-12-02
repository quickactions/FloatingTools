using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Controls.NoteTable;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Notes.Tables;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Notes.Ai;
using FloatingTools.Tests.Views;
using static FloatingTools.Tests.Controls.NoteRichText.NoteFormattingToolbarTests;
using Fixture = FloatingTools.Tests.Controls.NoteRichText.NotesRichEditorViewTests.Fixture;

namespace FloatingTools.Tests.Notes.Tables;

/// <summary>
/// One text selection on the note page. Every paragraph and every table cell is its own editor;
/// moving to another cell or paragraph, or pressing elsewhere on the page, collapses the
/// previous selection to its caret (it is not merely hidden), so it is never shown, acted on or
/// restored again. The toolbar, its AI actions, menus and the page's scroll bar keep the
/// selection they act on.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NoteTableSelectionTests
{
    private static TableNoteBlock Mixed() => NoteTables.FromCells(
    [
        [new TextNoteBlock { Text = "שוקולד" }, new TextNoteBlock { Text = "שולחן" }, new TextNoteBlock { Text = "כדור" }],
        [new TextNoteBlock { Text = "דקרק" }, new TextNoteBlock { Text = "apple pie" }, new TextNoteBlock { Text = "banana split" }],
        [new TextNoteBlock { Text = "cherry" }, new TextNoteBlock { Text = "תפוח" }, new TextNoteBlock { Text = "date palm" }]
    ], headerRow: true);

    private const string Above = "English paragraph above";
    private const string Below = "פסקה בעברית מתחת";

    [Fact]
    public void SelectingInAnotherCell_CollapsesThePreviousOne_AndReturningDoesNotRestoreIt()
        => Run((f, table) =>
        {
            var hebrew = table.EditorAt(0, 0)!;
            Select(f, hebrew, 0, hebrew.Text.Length);
            AssertOnlySelection(f, hebrew);

            var english = table.EditorAt(1, 1)!;
            Select(f, english, 0, 5); // "apple"
            AssertOnlySelection(f, english);
            Assert.Equal(0, hebrew.SelectionLength); // collapsed, not just drawn as inactive
            Assert.Equal("שוקולד", hebrew.Text); // and nothing else of it changed

            // Moving the keyboard into a cell (without selecting) is enough.
            var other = table.EditorAt(2, 1)!;
            f.FocusEditor(other);
            AssertNoSelection(f);

            // Returning to a cell gives a caret, never the old selection.
            f.FocusEditor(english);
            Assert.Equal(0, english.SelectionLength);
            f.FocusEditor(hebrew);
            Assert.Equal(0, hebrew.SelectionLength);
            AssertNoSelection(f);
        });

    [Fact]
    public void APressElsewhereOnTheNote_CollapsesTheSelection_EvenWhenItsCellNoLongerHasTheKeyboard()
        => Run((f, table) =>
        {
            var cell = table.EditorAt(1, 2)!;
            Select(f, cell, 0, 6);

            // A press on the table's frame (no editor there).
            PressAt(table);
            AssertNoSelection(f);

            // The window losing the keyboard keeps the selection (it is still the one to come
            // back to); the next press elsewhere on the page clears it.
            Select(f, cell, 0, 6);
            Keyboard.ClearFocus();
            f.Drain();
            Assert.Equal(6, cell.SelectionLength);
            PressAt(table.ActionsButton);
            AssertNoSelection(f);

            // A press on the page itself, below the text.
            Select(f, cell, 0, 6);
            PressAt(f.Scroll);
            AssertNoSelection(f);
        });

    [Fact]
    public void ThePagesScrollBar_TheSelectionItself_AndARightClickInIt_KeepTheSelection()
        => Run((f, table) =>
        {
            var cell = table.EditorAt(1, 1)!;
            Select(f, cell, 0, 5);

            var scrollBar = AnchoredMenuTests.Descendants<ScrollBar>(f.Scroll).First();
            PressAt(scrollBar);
            Assert.Equal((0, 5), (cell.SelectionStart, cell.SelectionLength));

            PressAt(cell, MouseButton.Right);
            Assert.Equal((0, 5), (cell.SelectionStart, cell.SelectionLength));
            AssertOnlySelection(f, cell);
        });

    [Fact]
    public void BetweenParagraphsAndCells_TheSelectionMovesInBothDirections()
        => Run((f, table) =>
        {
            var above = f.Editor(f.Vm.ActiveBlocks.OfType<TextNoteBlock>().First());
            var below = f.Editor(f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Last());
            Assert.Equal(Above, above.Text);
            Assert.Equal(Below, below.Text);

            Select(f, above, 0, 7); // "English"
            var cell = table.EditorAt(0, 1)!;
            Select(f, cell, 0, 3);
            AssertOnlySelection(f, cell);
            Assert.Equal(0, above.SelectionLength);

            Select(f, below, 0, 4); // "פסקה"
            AssertOnlySelection(f, below);
            Assert.Equal(0, cell.SelectionLength);

            // A paragraph to a paragraph, across the table.
            Select(f, above, 8, 9);
            AssertOnlySelection(f, above);

            // A press on another paragraph collapses this one before the keyboard moves.
            PressAt(below);
            AssertNoSelection(f);
        });

    [Fact]
    public void Formatting_AppliesToTheActiveCellsSelectionOnly_KeepsIt_AndIsOneUndoStep()
        => Run((f, table) =>
        {
            var first = table.EditorAt(1, 1)!;
            Select(f, first, 0, first.Text.Length);
            var second = table.EditorAt(1, 2)!;
            Select(f, second, 0, 6); // "banana"

            var toolbar = second.FormattingToolbar;
            Assert.True(toolbar.IsShown, "the toolbar is shown for the active cell's selection");
            Press(f, toolbar.BoldButton); // a real press on the toolbar first reaches the page

            Assert.Equal("bold[0,6)", Marks(second));
            Assert.Equal(string.Empty, Marks(first));
            Assert.True(second.IsKeyboardFocusWithin);
            Assert.Equal((0, 6), (second.SelectionStart, second.SelectionLength)); // kept for the next action
            AssertOnlySelection(f, second);

            ApplicationCommands.Undo.Execute(null, second);
            f.Drain();
            Assert.Equal(string.Empty, Marks(second));
            ApplicationCommands.Redo.Execute(null, second);
            f.Drain();
            Assert.Equal("bold[0,6)", Marks(second));
        });

    [Fact]
    public void AnAiAction_OnACellsSelection_SendsOnlyThatText_AndReplacesOnlyIt()
        => Run((f, table) =>
        {
            var service = new FakeNoteAiService();
            var assistant = new NoteAiAssistant(service, isRenderableLatex: null, openInQuickChat: null,
                localInterpreter: () => ShorthandMathInterpreter.Default);
            NoteFormattingToolbar.SetAssistant(f.View, assistant);

            var stale = table.EditorAt(0, 1)!;
            Select(f, stale, 0, stale.Text.Length);
            var cell = table.EditorAt(2, 2)!;
            var h = new NoteAiToolbarTests.Harness(f, cell, service, assistant);
            f.FocusEditor(cell);
            var toolbar = h.OpenAi(0, 4); // "date"
            AssertOnlySelection(f, cell); // opening AI keeps the selection it acts on

            service.Replies(NoteAiResponseKind.Replacement, "fig");
            Press(f, toolbar.AiRewriteButton);
            h.Finish();
            Assert.Equal("date", Assert.Single(service.Requests).SelectedText);
            Assert.Equal((0, 4), (cell.SelectionStart, cell.SelectionLength));
            AssertOnlySelection(f, cell);

            Press(f, toolbar.AiReplaceButton);
            Assert.Equal("fig palm", cell.Text);
            Assert.Equal("fig palm", ((TextNoteBlock)cell.DataContext).Text);
            Assert.Equal("שולחן", stale.Text);
            ApplicationCommands.Undo.Execute(null, cell);
            f.Drain();
            Assert.Equal("date palm", cell.Text);
        });

    [Fact]
    public void TabShiftTabAndArrows_LeaveOneSelection_TheCellMovedTo()
        => Run((f, table) =>
        {
            var start = table.EditorAt(1, 0)!;
            Select(f, start, 0, 2);

            f.Key(start, Key.Tab);
            var next = table.EditorAt(1, 1)!;
            Assert.True(next.IsKeyboardFocusWithin);
            Assert.Equal("apple pie", next.Selection.Text.TrimEnd()); // Tab selects the cell it goes to
            AssertOnlySelection(f, next);

            f.Key(next, Key.Tab);
            var third = table.EditorAt(1, 2)!;
            AssertOnlySelection(f, third);

            f.Key(third, Key.Tab); // wraps to the next row
            Assert.True(table.EditorAt(2, 0)!.IsKeyboardFocusWithin);
            AssertOnlySelection(f, table.EditorAt(2, 0)!);

            ShiftTab(f, table.EditorAt(2, 0)!);
            Assert.True(third.IsKeyboardFocusWithin);
            AssertOnlySelection(f, third);

            // Up from a selection: a caret in the cell above, no selection anywhere.
            f.Key(third, Key.Up);
            Assert.True(table.EditorAt(0, 2)!.IsKeyboardFocusWithin);
            AssertNoSelection(f);
            Select(f, table.EditorAt(0, 2)!, 0, 2);
            f.Key(table.EditorAt(0, 2)!, Key.Down);
            Assert.True(third.IsKeyboardFocusWithin);
            AssertNoSelection(f);
        });

    [Fact]
    public void ManySelectionChanges_AcrossCellsAndParagraphs_NeverLeaveMoreThanOne()
        => Run((f, table) =>
        {
            var editors = new List<NoteRichTextEditor>();
            for (var row = 0; row < 3; row++)
            for (var column = 0; column < 3; column++)
                editors.Add(table.EditorAt(row, column)!);
            editors.Insert(0, f.Editor(f.Vm.ActiveBlocks.OfType<TextNoteBlock>().First()));
            editors.Add(f.Editor(f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Last()));

            var random = new Random(7);
            for (var step = 0; step < 40; step++)
            {
                var editor = editors[random.Next(editors.Count)];
                var length = Math.Max(1, random.Next(editor.Text.Length + 1));
                if (step % 5 == 4)
                {
                    // A selection made by a command in a cell without the keyboard is still the one selection.
                    editor.Select(0, length);
                    f.Drain();
                }
                else
                {
                    Select(f, editor, 0, length);
                }

                AssertOnlySelection(f, editor);
            }

            Assert.Equal(Mixed().Cells.Select(cell => cell.Text), f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single().Cells.Select(cell => cell.Text));
        });

    [Fact]
    public void TypingAfterReturningToACell_TypesAtTheCaret_UndoAndRedoAreUnaffected()
        => Run((f, table) =>
        {
            var cell = table.EditorAt(2, 0)!;
            f.FocusEditor(cell);
            cell.CaretIndex = cell.Text.Length;
            f.Type(cell, "s");
            Assert.Equal("cherrys", cell.Text);

            Select(f, cell, 0, 3);
            var caret = cell.CaretIndex;
            Select(f, table.EditorAt(0, 0)!, 0, 2);
            f.FocusEditor(cell);
            Assert.Equal(0, cell.SelectionLength);
            Assert.Equal(caret, cell.CaretIndex); // the caret stays where the selection's moving end was

            // Typing replaces nothing: the old selection is gone, not just hidden.
            f.Type(cell, "!");
            Assert.Equal("che!rrys", cell.Text);
            ApplicationCommands.Undo.Execute(null, cell);
            f.Drain();
            Assert.Equal("cherrys", cell.Text);
            ApplicationCommands.Undo.Execute(null, cell);
            f.Drain();
            Assert.Equal("cherry", cell.Text);
            ApplicationCommands.Redo.Execute(null, cell);
            f.Drain();
            Assert.Equal("cherrys", cell.Text);
        });

    // ------------------------------------------------------------------ fixture

    private static void Run(Action<Fixture, NoteTableControl> test) =>
        WpfTestApplication.Run(() =>
        {
            using var f = new Fixture([new TextNoteBlock { Text = Above }, Mixed(), new TextNoteBlock { Text = Below }], true, 460);
            f.Drain();
            var table = f.View.FindTableControl(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single())
                ?? throw new InvalidOperationException("the table is not shown");
            test(f, table);
        });

    /// <summary>The keyboard into the editor, then a selection in it (as a drag or Shift+arrows makes).</summary>
    private static void Select(Fixture f, NoteRichTextEditor editor, int start, int length)
    {
        f.FocusEditor(editor);
        editor.Select(start, length);
        f.Drain();
        Assert.Equal(length, editor.SelectionLength);
    }

    private static void PressAt(UIElement target, MouseButton button = MouseButton.Left)
    {
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
    }

    private static void ShiftTab(Fixture f, NoteRichTextEditor editor)
    {
        var shift = NoteTableControl.Modifiers;
        NoteTableControl.Modifiers = () => ModifierKeys.Shift;
        try
        {
            f.Key(editor, Key.Tab);
        }
        finally
        {
            NoteTableControl.Modifiers = shift;
        }
    }

    private static IReadOnlyList<NoteRichTextEditor> Selections(Fixture f) =>
        AnchoredMenuTests.Descendants<NoteRichTextEditor>(f.View).Where(editor => editor.SelectionLength > 0).ToList();

    private static void AssertOnlySelection(Fixture f, NoteRichTextEditor editor)
    {
        var selections = Selections(f);
        Assert.True(selections.Count == 1 && ReferenceEquals(selections[0], editor),
            $"expected one selection, in '{editor.Text}'; found {selections.Count}: {string.Join(", ", selections.Select(e => $"'{e.Text}'"))}");
    }

    private static void AssertNoSelection(Fixture f)
    {
        var selections = Selections(f);
        Assert.True(selections.Count == 0, $"no selection expected; found {string.Join(", ", selections.Select(e => $"'{e.Text}'"))}");
    }
}
