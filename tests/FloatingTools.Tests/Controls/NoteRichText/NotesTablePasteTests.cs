using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FloatingTools.App.Controls.ChatMarkdown;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Platform.Windows;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>
/// A table copied in Quick Chat and pasted in Notes, through the real clipboard: the answer's
/// own Copy and Paste commands on one side, the note's editor on the other.
/// </summary>
public sealed partial class NotesRichEditorViewTests
{
    private const string TableAnswer =
        "Intro line\n\n| שם | Value | Note |\n|---|---|---|\n| אבג | 1 |  |\n|  | two words | $x^2$ |\n\nAfter line";

    private static string Cells(TableNoteBlock table) =>
        string.Join(" / ", table.Rows.Select(row => string.Join(";", row.Cells.Select(cell => cell.Text))));

    private static void Paste(Fixture f, TextNoteBlock into, int caret)
    {
        var editor = f.Editor(into);
        f.FocusEditor(editor);
        editor.CaretIndex = caret;
        ApplicationCommands.Paste.Execute(null, editor);
        var text = into.Text;
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until && !f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Any() && into.Text == text) f.Drain();
        f.Drain();
    }

    [Fact]
    public void ATableSelectedInAnAnswer_PastesIntoANoteAsATable()
        => Run(f =>
        {
            var answer = new ChatMarkdownView { Markdown = TableAnswer };
            answer.SelectAll();
            ApplicationCommands.Copy.Execute(null, answer);
            Assert.Contains("two words", Clipboard.GetText()); // other programs still get the text

            Paste(f, f.First, 6);

            var table = Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            Assert.Equal("שם;Value;Note / אבג;1; / ;two words;$x^2$", Cells(table));
        }, true, new TextNoteBlock { Text = "before\nafter" });

    [Fact]
    public void AnAnswerCopiedWithItsCopyButton_PastesIntoANoteWithItsTable()
        => Run(f =>
        {
            new WindowsClipboardService().SetMarkdown(TableAnswer);

            Paste(f, f.First, 6);

            var table = Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            Assert.Equal("שם;Value;Note / אבג;1; / ;two words;$x^2$", Cells(table));
        }, true, new TextNoteBlock { Text = "before\nafter" });

    private const string PlainTable = "| שם | Value |\n|---|---|\n| אבג | two words |\n|  | last |";

    private static ChatMarkdownView Answer(string markdown) => new() { Markdown = markdown };

    private static System.Windows.Documents.TableCell Cell(ChatMarkdownView view, int row, int column) =>
        view.Document.Blocks.OfType<System.Windows.Documents.Table>().Single().RowGroups[0].Rows[row].Cells[column];

    private static string CellText(System.Windows.Documents.TableCell cell) =>
        new System.Windows.Documents.TextRange(cell.ContentStart, cell.ContentEnd).Text.Trim();

    [Fact]
    public void ATableWithoutFormulas_KeepsTheRichFormatsForOtherPrograms_AndUndoRedoesThePaste()
        => Run(f =>
        {
            var answer = Answer(PlainTable);
            answer.SelectAll();
            ApplicationCommands.Copy.Execute(null, answer);
            Assert.True(Clipboard.ContainsData(DataFormats.Rtf), "Word and others still get a table");

            Paste(f, f.First, 6);
            Assert.Equal("before | TableNoteBlock | after", Shape(f));
            Assert.Equal("שם;Value / אבג;two words / ;last", Cells(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single()));

            History(f, FloatingTools.App.Notes.NotesHistoryAction.DocumentUndo);
            Assert.Equal("before\nafter", Shape(f));
            History(f, FloatingTools.App.Notes.NotesHistoryAction.DocumentRedo);
            Assert.Equal("before | TableNoteBlock | after", Shape(f));
        }, true, new TextNoteBlock { Text = "before\nafter" });

    [Fact]
    public void ABlockOfCells_PastesAsHighlighted_AndLiteralCharactersStayLiteral()
        => Run(f =>
        {
            var answer = Answer("| a | b | c |\n|---|---|---|\n| skip | 1\\. \\*not bold\\* | [x](y) a_b_ # \\| \\\\ & < |\n| skip | \\(x\\) | \\$5 and \\$6 |");
            var expected = new[] { CellText(Cell(answer, 1, 1)), CellText(Cell(answer, 1, 2)), CellText(Cell(answer, 2, 2)) };
            // From the bigger column back to the smaller: WPF highlights columns 2-3 of both rows.
            answer.Selection.Select(Cell(answer, 1, 2).ContentStart, Cell(answer, 2, 1).ContentEnd);
            Assert.DoesNotContain("skip", answer.Selection.Text);
            ApplicationCommands.Copy.Execute(null, answer);

            Paste(f, f.First, 6);

            var table = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single();
            Assert.Equal(2, table.ColumnCount);
            Assert.Equal([expected[0], expected[1]], table.Rows[0].Cells.Select(cell => cell.Text));
            Assert.Equal(["$x$", expected[2]], table.Rows[1].Cells.Select(cell => cell.Text));
            var money = table.Rows[1].Cells[1]; // the dollar signs stay money, not a formula
            Assert.False(InlineMathText.ContainsFormula(money.Text, money.MathEscapes));
        }, true, new TextNoteBlock { Text = "before\nafter" });

    [Fact]
    public void TwoCellsOfOneRow_PasteAsATableOfThoseTwo()
        => Run(f =>
        {
            var answer = Answer("| a | b | c |\n|---|---|---|\n| one | two | three |");
            answer.Selection.Select(Cell(answer, 1, 1).ContentStart, Cell(answer, 1, 2).ContentEnd);
            ApplicationCommands.Copy.Execute(null, answer);

            Paste(f, f.First, 6);

            Assert.Equal("two;three", Cells(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single()));
        }, true, new TextNoteBlock { Text = "before\nafter" });

    [Theory]
    [InlineData(1, ";")]
    [InlineData(0, "one;")]
    public void EmptyAndMixedCells_CopiedWithCtrlC_PasteAsThoseCells(int fromColumn, string expected)
        => Run(f =>
        {
            var answer = Answer(GappedAnswer);
            answer.Selection.Select(Cell(answer, 1, fromColumn).ContentStart, Cell(answer, 1, fromColumn + 1).ContentEnd);
            ApplicationCommands.Copy.Execute(null, answer);

            Paste(f, f.First, 6);

            Assert.Equal(expected, Cells(Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>())));
        }, true, new TextNoteBlock { Text = "before\nafter" });

    [Fact]
    public void AddSelectionToNotes_SendsASelectedTableAsATable()
        => Run(f =>
        {
            var destinations = new CapturedSelection();
            var answer = Answer(PlainTable);
            answer.NotesDestinations = destinations;
            answer.SelectAll();
            answer.BuildContextMenu();

            var added = Await(f, f.Vm.AddToNotesAsync(destinations.Text!, FloatingTools.App.Services.Operations.NotesContentKind.Markdown, appendTo: null));

            Assert.True(added.Succeeded, added.Message);
            Assert.Equal("שם;Value / אבג;two words / ;last", Cells(f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single()));
        }, true, new TextNoteBlock { Text = "before" });

    private const string GappedAnswer =
        "Intro line\n\n| a | b | c |\n|---|---|---|\n| one |  |  |\n| two |  |  |\n\nAfter line";

    [Theory]
    [InlineData(1, 1, 1, 2, ";")]
    [InlineData(1, 1, 2, 2, "; / ;")]
    [InlineData(1, 0, 1, 1, "one;")]
    public void AddSelectionToNotes_SendsOnlyTheSelectedCells_EmptyOrNot(
        int fromRow, int fromColumn, int toRow, int toColumn, string expected)
        => Run(f =>
        {
            var answer = Answer(GappedAnswer);
            answer.Selection.Select(Cell(answer, fromRow, fromColumn).ContentStart, Cell(answer, toRow, toColumn).ContentEnd);

            var header = AddThroughTheMenu(f, answer);

            Assert.Equal("Add selection to Notes", header);
            var table = Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            Assert.Equal(expected, Cells(table));
            Assert.All(f.Vm.ActiveBlocks.OfType<TextNoteBlock>(), block => Assert.Equal("", block.Text));
        }, true, new TextNoteBlock { Text = "before" });

    [Theory]
    [InlineData(false, "Add answer to Notes")]
    [InlineData(true, "Add selection to Notes")]
    public void AddToNotes_WithoutSelectedCells_SendsTheAnswerOrTheSelectedWords(bool selectWords, string expectedHeader)
        => Run(f =>
        {
            var answer = Answer(GappedAnswer);
            var intro = answer.Document.Blocks.FirstBlock;
            if (selectWords) answer.Selection.Select(intro.ContentStart, intro.ContentEnd);

            var header = AddThroughTheMenu(f, answer);

            Assert.Equal(expectedHeader, header);
            var texts = f.Vm.ActiveBlocks.OfType<TextNoteBlock>().Select(block => block.Text).Where(text => text.Length > 0);
            if (selectWords)
            {
                Assert.Equal(["Intro line"], texts);
                Assert.Empty(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            }
            else
            {
                Assert.Equal(["Intro line", "After line"], texts);
                Assert.Equal("a;b;c / one;; / two;;", Cells(Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>())));
            }
        }, true, new TextNoteBlock { Text = "before" });

    /// <summary>Opens the answer's menu and chooses "New note"; returns the Notes item's header.</summary>
    private static string AddThroughTheMenu(Fixture f, ChatMarkdownView answer)
    {
        Task<FloatingTools.App.Services.Operations.OperationResult<Guid>>? adding = null;
        var destinations = new CapturedSelection();
        destinations.Add = appendTo => adding = f.Vm.AddToNotesAsync(
            destinations.Text!, FloatingTools.App.Services.Operations.NotesContentKind.Markdown, appendTo);
        answer.NotesDestinations = destinations;
        answer.ContextMenu ??= new ContextMenu();
        answer.BuildContextMenu();
        var notes = answer.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Items.Count > 0);

        notes.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, FloatingTools.App.SharedUi.Controls.NotesDestinationMenu.NewNoteHeader))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.NotNull(adding);
        var added = Await(f, adding);
        Assert.True(added.Succeeded, added.Message);
        return (string)notes.Header;
    }

    [Theory]
    [InlineData("one cell")]
    [InlineData("prose")]
    [InlineData("text from another program")]
    public void TextWithoutATable_PastesAsItAlwaysDid(string source)
        => Run(f =>
        {
            string expected;
            if (source == "text from another program")
            {
                Clipboard.SetText(expected = "| a | b |\r\n|---|---|");
            }
            else
            {
                var answer = Answer(source == "prose" ? "plain **words** here" : PlainTable);
                if (source == "prose") answer.SelectAll();
                else answer.Selection.Select(Cell(answer, 1, 1).ContentStart, Cell(answer, 1, 1).ContentEnd);
                ApplicationCommands.Copy.Execute(null, answer);
                expected = source == "prose" ? "plain words here" : "two words";
            }

            Paste(f, f.First, 0);

            var block = Assert.IsType<TextNoteBlock>(Assert.Single(f.Vm.ActiveBlocks));
            Assert.Equal(expected.ReplaceLineEndings("\n"), block.Text.ReplaceLineEndings("\n").TrimEnd());
        }, true, new TextNoteBlock { Text = "" });

    [Fact]
    public void ATablePastedIntoATableCell_StaysText_AndTablesDoNotNest()
        => Run(f =>
        {
            new WindowsClipboardService().SetMarkdown(PlainTable);
            var cell = f.Vm.ActiveBlocks.OfType<TableNoteBlock>().Single().Rows[0].Cells[0];
            var editor = f.Editor(cell);
            f.FocusEditor(editor);

            ApplicationCommands.Paste.Execute(null, editor);
            f.Drain();

            Assert.Single(f.Vm.ActiveBlocks.OfType<TableNoteBlock>());
            Assert.Contains("two words", editor.Text);
        }, true, FloatingTools.App.Notes.Tables.NoteTables.FromCells(
            [[new TextNoteBlock(), new TextNoteBlock()]], headerRow: false));

    [Theory]
    [InlineData(0, "Intro | TableNoteBlock | After | line")]
    [InlineData(2, "li | Intro | TableNoteBlock | After | ne")]
    [InlineData(4, "line | Intro | TableNoteBlock | After")]
    public void PastedTextAroundATable_StaysApartFromTheLineItWentInto(int caret, string expected)
        => Run(f =>
        {
            new WindowsClipboardService().SetMarkdown("Intro\n\n" + PlainTable + "\n\nAfter");

            Paste(f, f.First, caret);

            Assert.Equal(expected, Shape(f));
        }, true, new TextNoteBlock { Text = "line" });

    private sealed class CapturedSelection : FloatingTools.App.Services.Operations.INotesDestinationProvider,
        FloatingTools.App.Services.Operations.INotesDestinationSource
    {
        public string? Text { get; private set; }
        public FloatingTools.App.Services.Operations.NoteHandoffTarget? LastOpenedNote => null;
        public Func<Guid?, Task>? Add { get; set; }
        public Task AddToNotesAsync(Guid? appendTo) => Add?.Invoke(appendTo) ?? Task.CompletedTask;

        public FloatingTools.App.Services.Operations.INotesDestinationSource For(string text)
        {
            Text = text;
            return this;
        }
    }
}
