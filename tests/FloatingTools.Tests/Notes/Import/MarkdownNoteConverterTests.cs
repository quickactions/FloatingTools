using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.SharedUi.Direction;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Notes.Import;

/// <summary>
/// N8: Markdown → ordinary Notes content, fixture by fixture (all synthetic). Each fixture
/// checks what a reader sees (the visible text, formulas as their own units) and how it is
/// styled, through the same formatting model the editor reads.
/// </summary>
public sealed class MarkdownNoteConverterTests(ITestOutputHelper output)
{
    internal const double DefaultPoints = 12;

    // ------------------------------------------------------------------ helpers

    /// <summary>The app's own check: a formula Notes can draw (the real renderer, on the UI thread).</summary>
    internal static bool Draws(string latex)
    {
        var draws = false;
        WpfTestApplication.Run(() => draws = InlineFormulaRendering.Render(latex, 20).IsRendered);
        return draws;
    }

    internal static MarkdownImportOptions Options => new(DefaultPoints, Draws);

    internal static IReadOnlyList<NoteBlock> Import(string markdown) => MarkdownNoteConverter.Convert(markdown, Options).Blocks;

    internal static TextNoteBlock SingleText(string markdown) => Assert.IsType<TextNoteBlock>(Assert.Single(Import(markdown)));

    /// <summary>What a reader sees: prose with "\n" between lines, each inline formula one "￼".</summary>
    internal static string Visible(TextNoteBlock block)
    {
        TextBlockFormatting.Resolve(block, out var units);
        return units.Text;
    }

    /// <summary>The one style the whole of <paramref name="fragment"/> has (it must have one).</summary>
    internal static CharacterStyle StyleOf(TextNoteBlock block, string fragment, int occurrence = 0)
    {
        var formatting = TextBlockFormatting.Resolve(block, out var units);
        var start = -1;
        for (var found = 0; found <= occurrence; found++)
        {
            start = units.Text.IndexOf(fragment, start + 1, StringComparison.Ordinal);
            Assert.True(start >= 0, $"'{fragment}' (#{occurrence}) in '{units.Text}'");
        }

        var style = formatting.StyleAt(start);
        for (var unit = start + 1; unit < start + fragment.Length; unit++)
            Assert.True(style == formatting.StyleAt(unit), $"'{fragment}' is styled unevenly at {unit}: {style} / {formatting.StyleAt(unit)}");
        return style;
    }

    internal static IReadOnlyList<string> Formulas(TextNoteBlock block)
    {
        TextBlockFormatting.Resolve(block, out var units);
        return Enumerable.Range(0, units.Length).Select(units.FormulaAt).OfType<InlineFormulaSpan>().Select(formula => formula.Latex).ToList();
    }

    internal static NoteDocument Note(IReadOnlyList<NoteBlock> blocks) =>
        new() { Id = Guid.NewGuid(), Blocks = new ObservableCollection<NoteBlock>(blocks) };

    private static CharacterStyle Bold => new(true, false, null, null, null);
    private static CharacterStyle Italic => new(false, true, null, null, null);
    private static CharacterStyle BoldItalic => new(true, true, null, null, null);
    private static CharacterStyle Code => new(false, false, null, null, MarkdownNoteConverter.CodeFontFamily);
    private static CharacterStyle LinkTo(string url) => new(false, false, NoteLinkPolicy.Normalize(url), null, null);

    // ------------------------------------------------------------------ 1–2 paragraphs

    [Fact]
    public void F01_PlainParagraph_IsOneUnformattedTextBlock()
    {
        var block = SingleText("Hello world, a plain paragraph.");

        Assert.Equal("Hello world, a plain paragraph.", block.Text);
        Assert.Null(block.Formatting);
        Assert.False(block.MathEscapes);
        Assert.Null(block.MathInputs);
        Assert.False(block.PreserveBoundaryBefore);
    }

    [Fact]
    public void F02_MultipleParagraphs_AreSeparatedByOneBlankLine_SoftBreaksJoin()
    {
        var block = SingleText("First paragraph.\n\nSecond paragraph\ncontinues here.\n\n\n\nThird.");

        // Markdown's own reading: a soft line break joins the paragraph's lines, any run of
        // blank lines separates paragraphs.
        Assert.Equal("First paragraph.\n\nSecond paragraph continues here.\n\nThird.", Visible(block));
        Assert.Null(block.Formatting);
    }

    // ------------------------------------------------------------------ 3 headings

    [Fact]
    public void F03_Headings_AreBoldAndLargerByLevel_AndGiveTheTitle()
    {
        var block = SingleText("""
            # Main title
            Intro text.
            ## Section two
            ### Third level
            #### Fourth level
            Setext title
            ============
            Setext two
            ----------
            """);

        Assert.Equal("Main title\n\nIntro text.\n\nSection two\n\nThird level\n\nFourth level\n\nSetext title\n\nSetext two", Visible(block));
        Assert.Equal(new CharacterStyle(true, false, null, NoteHeadingStyle.PointsFor(1, DefaultPoints), null), StyleOf(block, "Main title"));
        Assert.Equal(new CharacterStyle(true, false, null, NoteHeadingStyle.PointsFor(2, DefaultPoints), null), StyleOf(block, "Section two"));
        Assert.Equal(new CharacterStyle(true, false, null, NoteHeadingStyle.PointsFor(3, DefaultPoints), null), StyleOf(block, "Third level"));
        Assert.Equal(Bold, StyleOf(block, "Fourth level"));
        Assert.Equal(StyleOf(block, "Main title"), StyleOf(block, "Setext title"));
        Assert.Equal(StyleOf(block, "Section two"), StyleOf(block, "Setext two"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, "Intro text."));
        // Larger by level, all above the default size.
        Assert.True(NoteHeadingStyle.PointsFor(1, DefaultPoints) > NoteHeadingStyle.PointsFor(2, DefaultPoints));
        Assert.True(NoteHeadingStyle.PointsFor(2, DefaultPoints) > NoteHeadingStyle.PointsFor(3, DefaultPoints));
        Assert.True(NoteHeadingStyle.PointsFor(3, DefaultPoints) > DefaultPoints);

        Assert.Equal("Main title", NoteTitlePolicy.AutomaticTitle(Note([block])));
    }

    [Theory]
    [InlineData(1, 12, 19.0)]
    [InlineData(2, 12, 16.0)]
    [InlineData(3, 12, 14.0)]
    [InlineData(1, 11, 17.5)]
    [InlineData(1, 60, 72.0)] // within the safe range
    [InlineData(3, 6, 7.0)]
    public void HeadingStyle_SizesAreHalfPointsRelativeToTheDefault(int level, double defaultPoints, double expected) =>
        Assert.Equal(expected, NoteHeadingStyle.PointsFor(level, defaultPoints));

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void HeadingStyle_LowLevelsAreBoldOnly(int level) => Assert.Null(NoteHeadingStyle.PointsFor(level, 12));

    [Fact]
    public void F03b_HeadingWithInlineFormatting_KeepsItsBoldAndAddsItalic()
    {
        var block = SingleText("## A *styled* heading");

        var points = NoteHeadingStyle.PointsFor(2, DefaultPoints);
        Assert.Equal(new CharacterStyle(true, false, null, points, null), StyleOf(block, "A "));
        Assert.Equal(new CharacterStyle(true, true, null, points, null), StyleOf(block, "styled"));
    }

    // ------------------------------------------------------------------ 4–6 emphasis

    [Fact]
    public void F04_Bold_BothSpellings()
    {
        var block = SingleText("Some **bold** and __strong__ text.");

        Assert.Equal("Some bold and strong text.", Visible(block));
        Assert.Equal(Bold, StyleOf(block, "bold"));
        Assert.Equal(Bold, StyleOf(block, "strong"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, " and "));
        Assert.Equal(2, block.Formatting!.Marks.Count);
    }

    [Fact]
    public void F05_Italic_BothSpellings()
    {
        var block = SingleText("Some *italic* and _emphasis_ text.");

        Assert.Equal("Some italic and emphasis text.", Visible(block));
        Assert.Equal(Italic, StyleOf(block, "italic"));
        Assert.Equal(Italic, StyleOf(block, "emphasis"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, "Some "));
    }

    [Fact]
    public void F06_NestedBoldAndItalic_Combine()
    {
        var block = SingleText("***both*** then **bold _inner_ end** and *it **b** it*");

        Assert.Equal("both then bold inner end and it b it", Visible(block));
        Assert.Equal(BoldItalic, StyleOf(block, "both"));
        Assert.Equal(Bold, StyleOf(block, "bold "));
        Assert.Equal(BoldItalic, StyleOf(block, "inner"));
        Assert.Equal(Bold, StyleOf(block, " end"));
        Assert.Equal(Italic, StyleOf(block, "it "));
        Assert.Equal(BoldItalic, StyleOf(block, "b", occurrence: 2));
        // Contiguous runs are one mark each, never one per token: bold "both", "bold inner
        // end", "b"; italic "both", "inner", "it b it".
        Assert.Equal(3, block.Formatting!.Marks.Count(mark => mark.Type == NoteMarkKind.Bold));
        Assert.Equal(3, block.Formatting!.Marks.Count(mark => mark.Type == NoteMarkKind.Italic));
    }

    // ------------------------------------------------------------------ 7 links

    [Fact]
    public void F07_Links_HttpAndHttpsBecomeNotesLinks_OtherTargetsStayReadableText()
    {
        var block = SingleText("""
            [Example](https://example.com/path?q=1) and <https://auto.example.org> and www.bare.example.net and
            [ref link][r] and [plain http](http://plain.example.com) and [mail](mailto:someone@example.com) and
            [script](javascript:alert(1)) and [file](file:///C:/secret.txt) and [anchor](#top) and **[bold link](https://bold.example.com)**.

            [r]: https://ref.example.com/docs
            """);

        var text = Visible(block);
        Assert.Equal(LinkTo("https://example.com/path?q=1"), StyleOf(block, "Example"));
        Assert.Equal(LinkTo("https://auto.example.org"), StyleOf(block, "https://auto.example.org"));
        Assert.NotNull(StyleOf(block, "www.bare.example.net").Link);
        Assert.Equal(LinkTo("https://ref.example.com/docs"), StyleOf(block, "ref link"));
        Assert.Equal(LinkTo("http://plain.example.com"), StyleOf(block, "plain http"));
        Assert.Equal(new CharacterStyle(true, false, NoteLinkPolicy.Normalize("https://bold.example.com"), null, null), StyleOf(block, "bold link"));

        // Never a link, and the target is shown as text (nothing to open by accident).
        Assert.Null(StyleOf(block, "mail").Link);
        Assert.Contains("mail (mailto:someone@example.com)", text);
        Assert.Null(StyleOf(block, "script").Link);
        Assert.Contains("script (javascript:alert(1))", text);
        Assert.Null(StyleOf(block, "file").Link);
        Assert.Contains("file (file:///C:/secret.txt)", text);
        Assert.Null(StyleOf(block, "anchor").Link);
        Assert.DoesNotContain("#top", text);
        // The reference definition is what the link points to, not text.
        Assert.DoesNotContain("[r]", text);
        Assert.All(block.Formatting!.Marks.Where(mark => mark.Type == NoteMarkKind.Link),
            mark => Assert.True(mark.Url!.StartsWith("http://", StringComparison.Ordinal) || mark.Url.StartsWith("https://", StringComparison.Ordinal), mark.Url));
    }

    // ------------------------------------------------------------------ 8–10 lists

    [Fact]
    public void F08_UnorderedList_IsBulletLines()
    {
        var block = SingleText("- one\n- **two**\n- three");

        Assert.Equal("• one\n• two\n• three", Visible(block));
        Assert.Equal(Bold, StyleOf(block, "two"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, "• "));
    }

    [Fact]
    public void F09_OrderedList_KeepsItsNumbersStartAndDelimiter()
    {
        var block = SingleText("1. one\n2. two\n3. three\n\n7) seven\n8) eight");

        Assert.Equal("1. one\n2. two\n3. three\n\n7) seven\n8) eight", Visible(block));
    }

    [Fact]
    public void F10_NestedLists_AreIndentedWithOneBulletPerLevel_AndLooseItemsKeepParagraphs()
    {
        var block = SingleText("""
            - a
              - b
                - c
            - d
              1. e
              2. f
            - first para

              second para
            - last
            """);

        Assert.Equal(
            "• a\n    ◦ b\n        ▪ c\n• d\n    1. e\n    2. f\n• first para\n\n    second para\n• last",
            Visible(block));
    }

    // ------------------------------------------------------------------ 11 quotes

    [Fact]
    public void F11_Blockquote_LinesStartWithAQuoteBar_NestedQuotesStack()
    {
        var block = SingleText("""
            > Quoted **bold**
            > continues
            >
            > Second paragraph
            >> nested
            """);

        Assert.Equal("│ Quoted bold continues\n│ \n│ Second paragraph\n│ \n│ │ nested", Visible(block));
        Assert.Equal(Bold, StyleOf(block, "bold"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, MarkdownNoteConverter.QuotePrefix));
    }

    // ------------------------------------------------------------------ 12–13 code

    [Fact]
    public void F12_InlineCode_IsMonospaceText()
    {
        var block = SingleText("Use `var x = 1;` and ``a `tick` b`` here.");

        Assert.Equal("Use var x = 1; and a `tick` b here.", Visible(block));
        Assert.Equal(Code, StyleOf(block, "var x = 1;"));
        Assert.Equal(Code, StyleOf(block, "a `tick` b"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, " here."));
    }

    [Fact]
    public void F13_FencedAndIndentedCode_KeepTheirLinesInMonospace_NoHighlighting()
    {
        var block = SingleText("""
            ```csharp
            var x = 1;

              Indented(**not bold**);
            ```

                indented code
                second
            """);

        Assert.Equal("var x = 1;\n\n  Indented(**not bold**);\n\nindented code\nsecond", Visible(block));
        Assert.Equal(Code, StyleOf(block, "var x = 1;"));
        Assert.Equal(Code, StyleOf(block, "  Indented(**not bold**);"));
        Assert.Equal(Code, StyleOf(block, "indented code"));
        Assert.Equal(Code, StyleOf(block, "second"));
        Assert.DoesNotContain("```", Visible(block));
        Assert.DoesNotContain("csharp", Visible(block)); // the info string is not content
    }

    // ------------------------------------------------------------------ 14 task lists

    [Fact]
    public void F14_TaskList_ShowsReadableBoxesNotControls()
    {
        var block = SingleText("- [ ] todo item\n- [x] done item\n- plain item");

        Assert.Equal("☐ todo item\n☑ done item\n• plain item", Visible(block));
    }

    // ------------------------------------------------------------------ 15 rules

    [Fact]
    public void F15_HorizontalRule_IsACentredRuleLine()
    {
        var block = SingleText("Above\n\n---\n\nBelow\n\n***");

        Assert.Equal($"Above\n\n{MarkdownNoteConverter.Rule}\n\nBelow\n\n{MarkdownNoteConverter.Rule}", Visible(block));
        var formatting = TextBlockFormatting.Resolve(block);
        Assert.Equal(NoteParagraphAlignment.Center, formatting.AlignmentOf(2));
        Assert.Equal(NoteParagraphAlignment.Center, formatting.AlignmentOf(6));
        Assert.Equal(NoteParagraphAlignment.Auto, formatting.AlignmentOf(0));
        Assert.Equal(NoteParagraphAlignment.Auto, formatting.AlignmentOf(4));
    }

    // ------------------------------------------------------------------ 16 tables

    [Fact]
    public void F16_Table_IsANotesTable_HeaderRow_NoCellLost()
    {
        // Pipe tables import as native tables (the full suite is NoteTableImportTests).
        var table = Assert.IsType<TableNoteBlock>(Assert.Single(Import("""
            | Name | Qty | Note |
            |:-----|----:|------|
            | Apple | 3 | *fresh* |
            | **Pear** | | [site](https://pear.example.com) |
            """)));

        Assert.True(table.HasHeaderRow);
        Assert.Equal(
            ["Name", "Qty", "Note", "Apple", "3", "fresh", "Pear", "", "site"],
            table.Rows.SelectMany(row => row.Cells).Select(Visible));
        Assert.Equal(CharacterStyle.Plain, StyleOf(table.Rows[1].Cells[0], "Apple"));
        Assert.Equal(Italic, StyleOf(table.Rows[1].Cells[2], "fresh"));
        Assert.Equal(Bold, StyleOf(table.Rows[2].Cells[0], "Pear"));
        Assert.Equal(LinkTo("https://pear.example.com"), StyleOf(table.Rows[2].Cells[2], "site"));
    }

    // ------------------------------------------------------------------ 17 raw HTML

    [Fact]
    public void F17_RawHtml_OnlyItsTextSurvives_NothingExecutableOrRemote()
    {
        var block = SingleText("""
            <div class="x">
            <p>Hello <b>there</b> &amp; welcome</p>
            <script>alert('owned')</script>
            <style>body{display:none}</style>
            <img src="https://tracker.example/pixel.png" onerror="alert(1)">
            <!-- secret comment -->
            </div>

            Inline <span onclick="steal()">kept text</span> and <br> after <script>inlineScript()</script>end<iframe src="https://evil.example"></iframe>.
            """);

        var text = Visible(block);
        Assert.Contains("Hello there & welcome", text);
        Assert.Contains("kept text", text);
        Assert.Contains("end.", text);
        foreach (var gone in new[] { "alert", "owned", "display:none", "secret comment", "steal", "tracker", "evil", "inlineScript", "<", ">" })
            Assert.DoesNotContain(gone, text);
        Assert.Null(block.Formatting); // no link to anywhere
    }

    [Fact]
    public void F17b_HtmlWithNothingToRead_LeavesNoGap()
    {
        var block = SingleText("Before\n\n<script>alert(1)</script>\n\n<span></span>\n\n<!-- note -->\n\nAfter");

        Assert.Equal("Before\n\nAfter", Visible(block));
    }

    // ------------------------------------------------------------------ 18 images

    [Fact]
    public void F18_Images_AreReadablePlaceholders_NothingLoaded()
    {
        var block = SingleText("""
            ![A cat](https://example.com/cat.png "Cat") then ![](images/local-diagram.png) then ![Chart](../charts/q3.svg) then ![x](data:image/png;base64,iVBORw0KGgo/AAAA+BBBB) end
            """);

        var text = Visible(block);
        Assert.Equal("[Image: A cat] then [Image: local-diagram.png] then [Image: Chart] (../charts/q3.svg) then [Image: x] end", text);
        // A web image is a link the user may open (Ctrl+Click); nothing is fetched.
        Assert.Equal(LinkTo("https://example.com/cat.png"), StyleOf(block, "[Image: A cat]"));
        Assert.Null(StyleOf(block, "[Image: local-diagram.png]").Link);
        Assert.Null(StyleOf(block, "[Image: Chart]").Link);
        Assert.DoesNotContain("base64", text);
        Assert.Empty(Import("![A cat](https://example.com/cat.png)").OfType<ImageNoteBlock>());
    }

    // ------------------------------------------------------------------ 19–20 math

    [Fact]
    public void F19_InlineAndDisplayFormulas_BecomeNativeFormulas()
    {
        var blocks = Import("""
            Energy $E=mc^2$ and $\frac{a}{b}$ done.

            $$
            \sum_{i=1}^{n} i
            $$

            After.
            """);

        Assert.Equal(3, blocks.Count);
        var first = Assert.IsType<TextNoteBlock>(blocks[0]);
        Assert.Equal("Energy ￼ and ￼ done.", Visible(first));
        Assert.Equal(["E=mc^2", @"\frac{a}{b}"], Formulas(first));
        Assert.Equal(@"Energy $E=mc^2$ and $\frac{a}{b}$ done.", first.Text); // Notes' own saved grammar
        Assert.DoesNotContain("$", Visible(first));

        var display = Assert.IsType<FormulaNoteBlock>(blocks[1]);
        Assert.Equal(@"\sum_{i=1}^{n} i", display.Source);
        Assert.Equal("After.", Visible(Assert.IsType<TextNoteBlock>(blocks[2])));

        // What the Notes editor reads back from the saved text: the same formulas.
        Assert.Equal(["E=mc^2", @"\frac{a}{b}"], InlineMathText.Parse(first.Text, first.MathInputs, first.MathEscapes).OfType<InlineFormulaSpan>().Select(span => span.Latex));
    }

    [Fact]
    public void F19b_FormattedFormula_KeepsTheStyleAroundIt()
    {
        var block = SingleText("**Bold $x^2$ text**");

        Assert.Equal("Bold ￼ text", Visible(block));
        Assert.Equal(Bold, StyleOf(block, "Bold ￼ text"));
    }

    [Fact]
    public void F20_MalformedMathAndPrices_StayText()
    {
        var block = SingleText(@"Broken $\frac{a}{$ stays, $x^{2$ too, and it costs $20 or $30 today.");

        Assert.Equal(@"Broken $\frac{a}{$ stays, $x^{2$ too, and it costs $20 or $30 today.", Visible(block));
        Assert.Empty(Formulas(block));
        // Saved so that Notes never reads those dollars as formulas.
        Assert.DoesNotContain(InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes), span => span is InlineFormulaSpan);
    }

    [Fact]
    public void F20b_MalformedDisplayMath_StaysReadableText()
    {
        var block = SingleText("Before\n\n$$\n\\frac{a}{\n$$\n\nAfter");

        Assert.Equal("Before\n\n$$\n\\frac{a}{\n$$\n\nAfter", Visible(block));
        Assert.Empty(Formulas(block));
    }

    // ------------------------------------------------------------------ 21–23 Unicode

    [Fact]
    public void F21_Hebrew_IsOneRightToLeftBlock_WithItsFormatting()
    {
        var block = SingleText("# כותרת ראשית\n\nשלום **עולם** וגם *נטוי*.\n\n- פריט אחד\n- פריט שני");

        Assert.Equal("כותרת ראשית\n\nשלום עולם וגם נטוי.\n\n• פריט אחד\n• פריט שני", Visible(block));
        Assert.Equal(Bold, StyleOf(block, "עולם"));
        Assert.Equal(Italic, StyleOf(block, "נטוי"));
        Assert.Equal(TextDirection.RightToLeft, TextDirectionResolver.Resolve(block.Text).Direction);
        Assert.Equal("כותרת ראשית", NoteTitlePolicy.AutomaticTitle(Note([block])));
    }

    [Fact]
    public void F22_MixedDirections_EachRunOfParagraphsGetsItsOwnBlockAndDirection()
    {
        var blocks = Import("""
            English first paragraph.

            פסקה בעברית עם English בתוכה.

            שורה נוספת בעברית.

            Back to English with עברית inside.
            """).Cast<TextNoteBlock>().ToList();

        Assert.Equal(3, blocks.Count);
        Assert.Equal("English first paragraph.", Visible(blocks[0]));
        Assert.Equal("פסקה בעברית עם English בתוכה.\n\nשורה נוספת בעברית.", Visible(blocks[1]));
        Assert.Equal("Back to English with עברית inside.", Visible(blocks[2]));
        Assert.Equal(
            [TextDirection.LeftToRight, TextDirection.RightToLeft, TextDirection.LeftToRight],
            blocks.Select(block => TextDirectionResolver.Resolve(block.Text).Direction));
        // Kept apart as written (never merged back into one direction).
        Assert.Equal([false, true, true], blocks.Select(block => block.PreserveBoundaryBefore));
    }

    [Fact]
    public void F23_Emoji_SurviveWholeWithFormattingAroundThem()
    {
        var block = SingleText("Party 🎉 time 👩‍💻 and **bold 🚀 rocket** 🇮🇱");

        Assert.Equal("Party 🎉 time 👩‍💻 and bold 🚀 rocket 🇮🇱", Visible(block));
        Assert.Equal(Bold, StyleOf(block, "bold 🚀 rocket"));
        Assert.Equal(CharacterStyle.Plain, StyleOf(block, " 🇮🇱"));
    }

    // ------------------------------------------------------------------ 24–25 empty

    [Theory]
    [InlineData("")]
    [InlineData("   \n\t\n  \r\n \n")]
    [InlineData("<!-- only a comment -->")]
    [InlineData("[r]: https://only.a.definition.example")]
    public void F24_F25_EmptyOrWhitespaceOnly_GivesNoContent(string markdown)
    {
        var result = MarkdownNoteConverter.Convert(markdown, Options);

        Assert.True(result.IsEmpty);
        Assert.Empty(result.Blocks);
    }

    // ------------------------------------------------------------------ 26–28 encodings, line endings

    [Fact]
    public async Task F26_Utf8WithByteOrderMark_DecodesWithoutTheMark()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("# Título ✓ שלום\n\nTexto")).ToArray();

        Assert.Equal("# Título ✓ שלום\n\nTexto", MarkdownImport.Decode(bytes));
        var result = await MarkdownImport.ConvertAsync(bytes, Options);
        var block = Assert.IsType<TextNoteBlock>(Assert.Single(result.Blocks));
        Assert.Equal("Título ✓ שלום\n\nTexto", Visible(block));
        Assert.DoesNotContain('\uFEFF', block.Text);
    }

    [Fact]
    public void F27_F28_CrlfAndLf_GiveTheSameNote()
    {
        const string lf = "# Title\n\nLine one\nline two  \nhard break\\\nafter backslash\n\n- a\n- b\n\n```\ncode\n```\n";
        var fromLf = SingleText(lf);
        var fromCrlf = SingleText(lf.Replace("\n", "\r\n"));

        Assert.Equal("Title\n\nLine one line two\nhard break\nafter backslash\n\n• a\n• b\n\ncode", Visible(fromLf));
        Assert.Equal(fromLf.Text, fromCrlf.Text);
        Assert.DoesNotContain('\r', fromCrlf.Text);
        Assert.Equal(fromLf.Formatting!.TextHash, fromCrlf.Formatting!.TextHash);
        Assert.Equal(fromLf.Formatting.Marks, fromCrlf.Formatting.Marks);
    }

    // ------------------------------------------------------------------ 29 malformed

    [Fact]
    public void F29_MalformedMarkdown_ImportsAsReadableText()
    {
        var block = SingleText("""
            **unclosed bold

            [broken link](

            *mixed **nesting* here**

            | a | b
            |--

            ```
            unclosed fence
            still code
            """);

        var text = Visible(block);
        Assert.Contains("**unclosed bold", text);
        Assert.Contains("[broken link](", text);
        Assert.Contains("nesting", text);
        Assert.Contains("unclosed fence\nstill code", text);
    }

    [Fact]
    public async Task F29b_DeepNesting_IsBoundedNotACrash()
    {
        var quotes = new string('>', 5000) + " deep quote";
        var lists = string.Concat(Enumerable.Range(0, 300).Select(level => new string(' ', level * 2) + "- level " + level + "\n"));
        var brackets = new string('[', 20000) + "text" + new string(']', 20000);
        var emphasis = string.Concat(Enumerable.Repeat("*a **b ", 3000)) + "end";

        foreach (var (markdown, text) in new[] { (quotes, "deep quote"), (lists, "level 299"), (brackets, "text"), (emphasis, "end") })
        {
            var result = await MarkdownImport.ConvertAsync(Encoding.UTF8.GetBytes(markdown), Options);
            Assert.NotEmpty(result.Blocks);
            Assert.Contains(text, string.Join("\n", result.Blocks.Cast<TextNoteBlock>().Select(Visible))); // nothing lost: past the limits, plain text
        }
    }

    // ------------------------------------------------------------------ 30 large

    /// <summary>A long, realistic document: sections with headings, emphasis, links, code and lists.</summary>
    internal static string LargeMarkdown(int sections)
    {
        var markdown = new StringBuilder();
        for (var index = 0; index < sections; index++)
        {
            markdown.Append("## Section ").Append(index).Append("\n\n");
            markdown.Append("Paragraph ").Append(index).Append(" with **bold**, *italic*, [a link](https://example.com/")
                .Append(index).Append(") and `code`, then more ordinary words to make it a real paragraph of prose.\n\n");
            markdown.Append("- item a\n- item b with **emphasis**\n\n");
        }

        return markdown.ToString();
    }

    [Fact]
    public async Task F30_LargeButReasonable_ConvertsQuickly_IntoModerateBlocksSplitBetweenMarkdownBlocks()
    {
        var markdown = LargeMarkdown(2500); // ~0.5 MB
        var bytes = Encoding.UTF8.GetBytes(markdown);
        Assert.InRange(bytes.Length, 400_000, MarkdownImport.MaximumBytes);

        var watch = Stopwatch.StartNew();
        var result = await MarkdownImport.ConvertAsync(bytes, Options);
        watch.Stop();
        output.WriteLine($"{bytes.Length / 1024} KB converted in {watch.ElapsedMilliseconds} ms into {result.Blocks.Count} blocks");

        var blocks = result.Blocks.Cast<TextNoteBlock>().ToList();
        Assert.True(blocks.Count > 1);
        Assert.All(blocks, block =>
        {
            var text = Visible(block);
            Assert.True(text.Length <= MarkdownNoteConverter.BlockCharacters, $"{text.Length} characters");
            Assert.True(text.Split('\n').Length <= MarkdownNoteConverter.BlockLines, $"{text.Split('\n').Length} lines");
            Assert.False(text.StartsWith('\n') || text.EndsWith('\n'), "split where Markdown blocks meet, the blank line between them dropped");
        });
        Assert.Equal([false, .. Enumerable.Repeat(true, blocks.Count - 1)], blocks.Select(block => block.PreserveBoundaryBefore));
        // Nothing lost or reordered: the blocks read as the one document, blank line for boundary.
        var whole = string.Join("\n\n", blocks.Select(Visible));
        Assert.StartsWith("Section 0\n\nParagraph 0 with bold, italic, a link and code", whole);
        var sections = Enumerable.Range(0, 2500).Select(index => whole.IndexOf($"Section {index}\n", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, sections);
        Assert.Equal(sections.Order(), sections);
        // Runs, not tokens: one mark per styled run (per section: the heading, "bold" and
        // "emphasis" bold; "italic"; the link; the heading's size; the code's family).
        int Count(NoteMarkKind kind) => blocks.Sum(block => block.Formatting!.Marks.Count(mark => mark.Type == kind));
        Assert.Equal(2500 * 3, Count(NoteMarkKind.Bold));
        Assert.Equal(2500, Count(NoteMarkKind.Italic));
        Assert.Equal(2500, Count(NoteMarkKind.Link));
        Assert.Equal(2500, Count(NoteMarkKind.FontSize));
        Assert.Equal(2500, Count(NoteMarkKind.FontFamily));
        Assert.True(watch.ElapsedMilliseconds < 8000, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void OneMarkdownBlockLongerThanATextBlock_IsSplitBetweenItsLines()
    {
        var items = Enumerable.Range(0, 2500).Select(index => $"- item {index}").ToList();

        var blocks = Import(string.Join("\n", items)).Cast<TextNoteBlock>().ToList();

        Assert.Equal(3, blocks.Count);
        Assert.All(blocks, block => Assert.True(Visible(block).Split('\n').Length <= MarkdownNoteConverter.BlockLines));
        Assert.Equal(items.Select(item => "• " + item[2..]), blocks.SelectMany(block => Visible(block).Split('\n')));
    }

    // ------------------------------------------------------------------ export round trip

    [Fact]
    public void ExportingAnImportedNote_AndImportingItAgain_KeepsItsTextAndMarkdownFormatting()
    {
        const string markdown = """
            # Heading one

            Some **bold** and *italic* and [a link](https://example.com/rt) and $x^2$ done.

            - first
            - second **strong**

            1. one
            2. two

            > quoted line

            `code` stays text, and | pipes | and \* stars \*

            | A | B |
            |---|---|
            | 1 | 2 |

            Ending שלום **עולם**
            """;
        var imported = Note(Import(markdown));
        imported.Title = "Round trip";

        var exported = Encoding.UTF8.GetString(FloatingTools.App.Services.NoteMarkdownExporter.Create(imported, "round-trip", DefaultPoints).Content);
        var againBlocks = Import(exported);
        var again = againBlocks.OfType<TextNoteBlock>().ToList();

        static string Whole(IEnumerable<NoteBlock> blocks) => string.Join("\n\n", blocks.Select(block => block switch
        {
            TableNoteBlock table => string.Join("\n", table.Rows.Select(row => string.Join(" | ", row.Cells.Select(Visible)))),
            TextNoteBlock text => Visible(text),
            _ => block.GetType().Name
        }));
        var before = Whole(imported.Blocks);
        var after = Whole(againBlocks);
        Assert.Single(againBlocks.OfType<TableNoteBlock>()); // the table is a table again
        Assert.Equal(before, after); // the content only: no title line is added
        Assert.StartsWith("# Heading one", exported); // the heading is written back as a heading

        // Bold, italic, links and formulas survive; sizes, code font and alignment are what
        // Markdown cannot say, so they come back as plain text (the documented degradation).
        var block = again.First(text => Visible(text).Contains("Some bold", StringComparison.Ordinal));
        Assert.True(StyleOf(block, "bold").Bold);
        Assert.True(StyleOf(block, "italic").Italic);
        Assert.Equal(NoteLinkPolicy.Normalize("https://example.com/rt"), StyleOf(block, "a link").Link);
        Assert.Contains("x^2", Formulas(block));
        var heading = again.First(text => Visible(text).Contains("Heading one", StringComparison.Ordinal));
        var original = imported.Blocks.OfType<TextNoteBlock>().First(text => Visible(text).Contains("Heading one", StringComparison.Ordinal));
        Assert.Equal(StyleOf(original, "Heading one"), StyleOf(heading, "Heading one")); // bold at the H1 size, as imported
        Assert.True(StyleOf(heading, "Heading one").Bold);
        var list = again.First(text => Visible(text).Contains("• second", StringComparison.Ordinal));
        Assert.True(StyleOf(list, "strong").Bold);
        Assert.Null(StyleOf(again.First(text => Visible(text).Contains("code stays", StringComparison.Ordinal)), "code").Family);
        Assert.True(StyleOf(again.Last(), "עולם").Bold);
    }

    // ------------------------------------------------------------------ the saved form

    [Fact]
    public void SavedForm_IsWhatEveryNotesWriterWrites_FormattingDescribesTheText()
    {
        foreach (var markdown in new[] { "**a** $x^2$ *b*", "# T\n\n- [x] done", "plain", "Cost \\$5 and $y$" })
        {
            foreach (var block in Import(markdown).OfType<TextNoteBlock>())
            {
                Assert.True(block.Formatting is null || block.Formatting.Describes(block.Text, block.MathEscapes), markdown);
                Assert.False(TextBlockFormatting.HasOpaqueFormatting(block));
            }
        }
    }

    [Fact]
    public void Escapes_AreResolvedToTheirCharacters()
    {
        var block = SingleText(@"\*not italic\* \# not heading \[not link\] 5 \$ dollars \\ backslash");

        Assert.Equal(@"*not italic* # not heading [not link] 5 $ dollars \ backslash", Visible(block));
        Assert.Null(block.Formatting);
        Assert.Empty(Formulas(block));
    }

    [Fact]
    public void YamlFrontMatter_IsKeptAsCodeText()
    {
        var block = SingleText("---\ntitle: Doc\ntags: [a]\n---\n\nBody");

        Assert.Equal("title: Doc\ntags: [a]\n\nBody", Visible(block));
        Assert.Equal(Code, StyleOf(block, "title: Doc"));
    }

    [Fact]
    public void ControlCharacters_AreDropped_TabsKept()
    {
        var block = SingleText("a\u0001b\u0007c\td\u001Fe");

        Assert.Equal("abc\tde", Visible(block));
    }
}
