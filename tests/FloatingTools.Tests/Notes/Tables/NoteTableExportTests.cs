using System.IO;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.Services;
using FloatingTools.Tests.Notes.Import;
using FloatingTools.Tests.Services.Pdf;
using M = DocumentFormat.OpenXml.Math;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FloatingTools.Tests.Notes.Tables;

/// <summary>
/// Tables in exports: Word gets a native, editable table (valid Open XML, header row repeated,
/// equations in cells, right to left for Hebrew); Markdown a standard pipe table that imports
/// back as the same table; PDF readable text in every cell, over several pages for a long
/// table, the text around it kept.
/// </summary>
public sealed class NoteTableExportTests
{
    private static TableNoteBlock Sample() => NoteTables.FromCells(
    [
        [Cell("Name"), Cell("Formula"), Cell("Note")],
        [NoteTableModelTests.BoldCell("Area"), Cell("$\\pi r^2$"), Cell("a | b")],
        [Cell("שטח"), Cell("two\nlines"), Cell("")]
    ], headerRow: true);

    private static TextNoteBlock Cell(string text) => new() { Text = text };

    private static NoteDocument Note(params NoteBlock[] blocks) => NoteTableModelTests.Note(blocks);

    // ------------------------------------------------------------------ Word

    [Fact]
    public void Word_ATableIsANativeTable_ValidOpenXml_HeaderRepeated_EquationInACell()
    {
        var result = NoteWordExporter.Create(Note(new TextNoteBlock { Text = "Before" }, Sample(), new TextNoteBlock { Text = "After" }));
        using var stream = new MemoryStream(result.Content);
        using var document = WordprocessingDocument.Open(stream, false);
        var errors = new OpenXmlValidator().Validate(document).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(error => $"{error.Description} {error.Path?.XPath}")));

        var body = document.MainDocumentPart!.Document!.Body!;
        var table = Assert.Single(body.Elements<W.Table>());
        var rows = table.Elements<W.TableRow>().ToList();
        Assert.Equal(3, rows.Count);
        Assert.NotNull(rows[0].TableRowProperties?.GetFirstChild<W.TableHeader>());
        Assert.Null(rows[1].TableRowProperties?.GetFirstChild<W.TableHeader>());
        Assert.All(rows, row => Assert.Equal(3, row.Elements<W.TableCell>().Count()));
        Assert.Equal(3, table.GetFirstChild<W.TableGrid>()!.Elements<W.GridColumn>().Count());

        string CellText(int row, int column) => rows[row].Elements<W.TableCell>().ElementAt(column).InnerText;
        Assert.Equal("Name", CellText(0, 0));
        Assert.Equal("a | b", CellText(1, 2));
        Assert.Equal("שטח", CellText(2, 0));
        // Header text is bold; a bold cell stays bold.
        Assert.All(rows[0].Descendants<W.Run>(), run => Assert.NotNull(run.RunProperties?.Bold));
        Assert.NotNull(rows[1].Elements<W.TableCell>().First().Descendants<W.Run>().First(run => run.InnerText == "Area").RunProperties!.Bold);
        // The formula is an editable Word equation, inside its cell.
        Assert.NotEmpty(rows[1].Elements<W.TableCell>().ElementAt(1).Descendants<M.OfficeMath>());
        // A cell's two lines are two paragraphs of that cell.
        Assert.Equal(2, rows[2].Elements<W.TableCell>().ElementAt(1).Elements<W.Paragraph>().Count());
        // An empty cell still has its paragraph (Word requires one).
        Assert.Single(rows[2].Elements<W.TableCell>().ElementAt(2).Elements<W.Paragraph>());

        var texts = body.Elements<W.Paragraph>().Select(paragraph => paragraph.InnerText).ToList();
        Assert.Contains("Before", texts);
        Assert.Contains("After", texts);
    }

    [Fact]
    public void Word_AHebrewTableRunsRightToLeft()
    {
        var hebrew = NoteTables.FromCells([[Cell("שם"), Cell("ערך")], [Cell("שטח"), Cell("גדול")]], headerRow: true);
        var result = NoteWordExporter.Create(Note(hebrew));
        using var document = WordprocessingDocument.Open(new MemoryStream(result.Content), false);

        var table = document.MainDocumentPart!.Document!.Body!.Elements<W.Table>().Single();
        Assert.NotNull(table.GetFirstChild<W.TableProperties>()!.GetFirstChild<W.BiDiVisual>());
    }

    // ------------------------------------------------------------------ Markdown

    [Fact]
    public void Markdown_ATableIsAPipeTable_ThatImportsBackAsTheSameTable()
    {
        var markdown = Encoding.UTF8.GetString(NoteMarkdownExporter.Create(Note(Sample()), "Table").Content);

        Assert.Contains("| Name | Formula | Note |", markdown);
        Assert.Contains("| --- | --- | --- |", markdown);
        Assert.Contains("**Area**", markdown);
        Assert.Contains("a \\| b", markdown);        // a pipe in a cell is escaped
        Assert.Contains("two<br>lines", markdown);   // a cell's own line break

        var table = Assert.IsType<TableNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import(markdown)));
        Assert.True(table.HasHeaderRow);
        Assert.Equal("Area", MarkdownNoteConverterTests.Visible(table.Rows[1].Cells[0]));
        Assert.True(MarkdownNoteConverterTests.StyleOf(table.Rows[1].Cells[0], "Area").Bold);
        Assert.Equal(["\\pi r^2"], MarkdownNoteConverterTests.Formulas(table.Rows[1].Cells[1]));
        Assert.Equal("a | b", MarkdownNoteConverterTests.Visible(table.Rows[1].Cells[2]));
        Assert.Equal("שטח", MarkdownNoteConverterTests.Visible(table.Rows[2].Cells[0]));
    }

    [Fact]
    public void Markdown_ATableWithoutAHeader_GetsAnEmptyOne_SoNoCellBecomesAHeading()
    {
        var table = NoteTables.FromCells([[Cell("1"), Cell("2")]], headerRow: false);
        var markdown = Encoding.UTF8.GetString(NoteMarkdownExporter.Create(Note(table), "Table").Content);

        Assert.Contains("|  |  |", markdown);
        Assert.Contains("| 1 | 2 |", markdown);
    }

    [Fact]
    public void Markdown_APipeInAFormula_DoesNotSplitTheCell()
    {
        var table = NoteTables.FromCells([[Cell("P"), Cell("Rule")], [Cell("$P(A)=\\frac{|A|}{|S|}$"), Cell("x | y")]], headerRow: true);
        var markdown = Encoding.UTF8.GetString(NoteMarkdownExporter.Create(Note(table), "Table").Content);

        var again = Assert.IsType<TableNoteBlock>(Assert.Single(MarkdownNoteConverterTests.Import(markdown)));
        Assert.Equal(2, again.ColumnCount);
        Assert.Equal(["P(A)=\\frac{|A|}{|S|}"], MarkdownNoteConverterTests.Formulas(again.Rows[1].Cells[0]));
        Assert.Equal("x | y", MarkdownNoteConverterTests.Visible(again.Rows[1].Cells[1]));
    }

    // ------------------------------------------------------------------ PDF

    [Fact]
    public void Pdf_EveryCellIsReadableText_AndTheTextAroundIsKept()
    {
        var result = PdfTestSupport.Export(Note(new TextNoteBlock { Text = "Before the table" }, Sample(), new TextNoteBlock { Text = "After the table" }));
        using var document = PdfTestSupport.Open(result);

        var text = PdfTestSupport.AllText(document);
        foreach (var expected in new[] { "Before the table", "Name", "Formula", "Area", "a | b", "two", "lines", "After the table" })
            Assert.Contains(expected, text);
        Assert.Contains("שטח", text.Replace("‏", string.Empty));
        Assert.True(text.IndexOf("Before the table", StringComparison.Ordinal) < text.IndexOf("Name", StringComparison.Ordinal));
        Assert.True(text.IndexOf("Area", StringComparison.Ordinal) < text.IndexOf("After the table", StringComparison.Ordinal));
    }

    [Fact]
    public void Pdf_ALongTable_ContinuesOnTheNextPages_NoRowIsLost()
    {
        var rows = new List<TextNoteBlock[]> { new[] { Cell("Row"), Cell("Value") } };
        for (var index = 1; index < NoteTables.MaximumRows; index++)
            rows.Add([Cell("row " + index), Cell("value number " + index + " with a few words to wrap in its cell")]);
        var table = NoteTables.FromCells(rows, headerRow: true);

        var result = PdfTestSupport.Export(Note(table));
        using var document = PdfTestSupport.Open(result);

        Assert.True(document.NumberOfPages >= 2, $"{document.NumberOfPages} page(s)");
        var text = PdfTestSupport.AllText(document);
        for (var index = 1; index < NoteTables.MaximumRows; index++)
            Assert.Contains("value number " + index + " ", text + " ");
    }

    [Fact]
    public void Pdf_AWideTable_FitsThePageWidth_ItsTextIsInsideThePage()
    {
        var cells = Enumerable.Range(1, NoteTables.MaximumColumns).Select(index => Cell("column" + index + " content")).ToArray();
        var table = NoteTables.FromCells([cells, cells.Select(cell => Cell(cell.Text)).ToArray()], headerRow: false);

        var result = PdfTestSupport.Export(Note(table));
        using var document = PdfTestSupport.Open(result);

        foreach (var page in PdfTestSupport.Pages(document))
        foreach (var letter in page.Letters)
        {
            Assert.InRange(letter.GlyphRectangle.Left, 0, PdfTestSupport.A4Width);
            Assert.InRange(letter.GlyphRectangle.Right, 0, PdfTestSupport.A4Width);
        }

        Assert.Contains("column10", PdfTestSupport.AllText(document).Replace(" ", string.Empty));
    }
}
