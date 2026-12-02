using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Notes.Tables;
using FloatingTools.Tests.Notes.Import;

namespace FloatingTools.Tests.Notes.Tables;

/// <summary>
/// Markdown and HTML tables import as native Notes tables: the header row, every cell with its
/// formatting and formulas, Hebrew and English, the blocks around them. Tables past the limits
/// stay readable text (nothing is cut); malformed tables never throw.
/// </summary>
public sealed class NoteTableImportTests
{
    private static string[][] Visible(TableNoteBlock table) =>
        table.Rows.Select(row => row.Cells.Select(MarkdownNoteConverterTests.Visible).ToArray()).ToArray();

    private static IReadOnlyList<string> Formulas(TextNoteBlock cell) =>
        InlineMathText.Parse(cell.Text, cell.MathInputs, cell.MathEscapes).OfType<InlineFormulaSpan>().Select(span => span.Latex).ToList();

    [Fact]
    public void AMarkdownTable_IsANotesTable_WithItsHeaderCellsAndFormatting()
    {
        var blocks = MarkdownNoteConverterTests.Import("""
            Prices today.

            | Name | Qty | Note |
            |:-----|:---:|------|
            | Apple | 3 | *fresh* |
            | **Pear** | | [site](https://pear.example.com) |

            After the table.
            """);

        Assert.Equal(3, blocks.Count);
        Assert.Equal("Prices today.", MarkdownNoteConverterTests.Visible(Assert.IsType<TextNoteBlock>(blocks[0])));
        var table = Assert.IsType<TableNoteBlock>(blocks[1]);
        Assert.True(table.HasHeaderRow);
        Assert.Equal([["Name", "Qty", "Note"], ["Apple", "3", "fresh"], ["Pear", "", "site"]], Visible(table));
        Assert.True(MarkdownNoteConverterTests.StyleOf(table.Rows[1].Cells[2], "fresh").Italic);
        Assert.True(MarkdownNoteConverterTests.StyleOf(table.Rows[2].Cells[0], "Pear").Bold);
        Assert.Equal("https://pear.example.com", MarkdownNoteConverterTests.StyleOf(table.Rows[2].Cells[2], "site").Link);
        // A centered column stays centered.
        Assert.Equal(NoteParagraphAlignment.Center, TextBlockFormatting.Resolve(table.Rows[1].Cells[1], out _).AlignmentOf(0));
        var after = Assert.IsType<TextNoteBlock>(blocks[2]);
        Assert.Equal("After the table.", MarkdownNoteConverterTests.Visible(after));
        Assert.True(after.PreserveBoundaryBefore);
    }

    [Fact]
    public void FormulasInCells_AreNativeFormulas_HebrewCellsKeepTheirText()
    {
        var table = Assert.IsType<TableNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import("""
            | מקרה | נוסחה |
            |---|---|
            | בחירה | $\dbinom{n}{r}$ |
            | סידור | $\dfrac{n!}{(n-r)!}$ |
            """)));

        Assert.Equal([@"\dbinom{n}{r}"], Formulas(table.Rows[1].Cells[1]));
        Assert.Equal([@"\dfrac{n!}{(n-r)!}"], Formulas(table.Rows[2].Cells[1]));
        Assert.Equal("בחירה", MarkdownNoteConverterTests.Visible(table.Rows[1].Cells[0]));
        Assert.True(NoteTables.IsRightToLeft(table));
    }

    [Fact]
    public void ATableLargerThanTheLimits_StaysReadableText_WithEveryCell()
    {
        var header = "| " + string.Join(" | ", Enumerable.Range(1, NoteTables.MaximumColumns + 1).Select(index => "H" + index)) + " |";
        var rule = "|" + string.Concat(Enumerable.Repeat("---|", NoteTables.MaximumColumns + 1));
        var row = "| " + string.Join(" | ", Enumerable.Range(1, NoteTables.MaximumColumns + 1).Select(index => "c" + index)) + " |";

        var block = Assert.IsType<TextNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import(string.Join("\n", header, rule, row))));

        var visible = MarkdownNoteConverterTests.Visible(block);
        Assert.Contains("H1 | H2", visible);
        Assert.Contains("c" + (NoteTables.MaximumColumns + 1), visible);
    }

    [Fact]
    public void ATableWithACellLongerThanTheLimit_StaysText()
    {
        var markdown = "| A |\n|---|\n| " + new string('x', NoteTables.MaximumCellCharacters + 1) + " |";
        Assert.IsType<TextNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import(markdown)));
    }

    [Fact]
    public void ShortRows_ArePaddedWithEmptyCells()
    {
        var table = Assert.IsType<TableNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import("""
            | A | B | C |
            |---|---|---|
            | 1 |
            | 1 | 2 | 3 |
            """)));

        Assert.Equal([["A", "B", "C"], ["1", "", ""], ["1", "2", "3"]], Visible(table));
    }

    [Fact]
    public void AQuickChatAnswer_IsCompact_ItsTableIsATable()
    {
        var blocks = MarkdownNoteConverter.Convert("""
            ## Summary

            | Step | Result |
            |---|---|
            | 1 | $x^2$ |

            - a point
            - another
            """, MarkdownNoteConverterTests.Options with { Compact = true }).Blocks;

        Assert.Equal(3, blocks.Count);
        Assert.Equal("Summary", MarkdownNoteConverterTests.Visible(Assert.IsType<TextNoteBlock>(blocks[0])));
        Assert.Equal(["x^2"], Formulas(Assert.IsType<TableNoteBlock>(blocks[1]).Rows[1].Cells[1]));
        Assert.Equal("• a point\n• another", MarkdownNoteConverterTests.Visible(Assert.IsType<TextNoteBlock>(blocks[2])));
    }

    // ------------------------------------------------------------------ HTML

    [Fact]
    public void AnHtmlTable_IsANotesTable_HeaderFromTheadOrThCells()
    {
        var blocks = HtmlNoteConverterTests.Convert("""
            <p>Intro</p>
            <table>
              <thead><tr><th>A</th><th>B</th></tr></thead>
              <tbody><tr><td>1</td><td><b>2</b></td></tr><tr><th>side</th><td>x</td></tr></tbody>
            </table>
            <p>Outro</p>
            """).Blocks;

        var table = Assert.IsType<TableNoteBlock>(blocks.Single(block => block is TableNoteBlock));
        Assert.True(table.HasHeaderRow);
        Assert.Equal([["A", "B"], ["1", "2"], ["side", "x"]], Visible(table));
        Assert.True(MarkdownNoteConverterTests.StyleOf(table.Rows[1].Cells[1], "2").Bold);
        Assert.True(MarkdownNoteConverterTests.StyleOf(table.Rows[2].Cells[0], "side").Bold); // a th outside the header row
        Assert.Equal("Outro", MarkdownNoteConverterTests.Visible(Assert.IsType<TextNoteBlock>(blocks[^1])));
    }

    [Fact]
    public void AnHtmlCellSpanningColumns_KeepsItsPlace()
    {
        var table = Assert.IsType<TableNoteBlock>(HtmlNoteConverterTests.Convert(
            "<table><tr><td>a</td><td>b</td><td>c</td></tr><tr><td colspan=\"2\">wide</td><td>z</td></tr></table>").Blocks
            .Single(block => block is TableNoteBlock));

        Assert.False(table.HasHeaderRow);
        Assert.Equal([["a", "b", "c"], ["wide", "", "z"]], Visible(table));
    }

    [Theory]
    [InlineData("<table><td>cell without row<tr>row<td>x</table>")]
    [InlineData("<table></table>")]
    [InlineData("<table><tr></tr><tr><td></td></tr></table>")]
    [InlineData("<table><tr><td colspan=\"99999\">x</td></tr></table>")]
    public void MalformedHtmlTables_NeverThrow(string html)
    {
        var result = HtmlNoteConverterTests.Convert(html);
        foreach (var table in result.Blocks.OfType<TableNoteBlock>())
        {
            Assert.All(table.Rows, row => Assert.Equal(table.ColumnCount, row.Cells.Count));
            Assert.True(NoteTables.FitsLimits(table.Rows.Count, table.ColumnCount));
        }
    }
}
