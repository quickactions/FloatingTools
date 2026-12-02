using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Import;
using static FloatingTools.Tests.Notes.Import.MarkdownNoteConverterTests;

namespace FloatingTools.Tests.Notes.Import;

/// <summary>
/// N14: HTML → ordinary, editable Notes content, mapped as Markdown import maps it. Tolerant
/// of malformed markup; never executes, fetches or reads anything the page refers to.
/// </summary>
public sealed class HtmlNoteConverterTests
{
    internal static HtmlImportResult Convert(string html) => HtmlNoteConverter.Convert(html, Options);

    private static IReadOnlyList<TextNoteBlock> Texts(string html) => Convert(html).Blocks.OfType<TextNoteBlock>().ToList();

    private static string All(string html) => string.Join("\n\n", Texts(html).Select(Visible));

    // A 1×1 PNG.
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    // ------------------------------------------------------------------ text and formatting

    [Fact]
    public void ParagraphsHeadingsAndInlineFormatting_BecomeNotesFormatting()
    {
        var block = Assert.Single(Texts("""
            <html><head><title>Lecture notes</title></head><body>
            <h1>Main heading</h1>
            <p>Some <b>bold</b>, <strong>strong</strong>, <i>italic</i>, <em>emphasis</em>, <u>underlined</u> and
               <code>code()</code> with a <a href="https://example.com/n14">link</a>.</p>
            <h4>Small heading</h4>
            </body></html>
            """));
        Assert.Equal("Main heading\n\nSome bold, strong, italic, emphasis, underlined and code() with a link.\n\nSmall heading", Visible(block));
        Assert.Equal(new CharacterStyle(true, false, null, NoteHeadingStyle.PointsFor(1, DefaultPoints), null), StyleOf(block, "Main heading"));
        Assert.True(StyleOf(block, "bold").Bold);
        Assert.True(StyleOf(block, "strong").Bold);
        Assert.True(StyleOf(block, "italic").Italic);
        Assert.True(StyleOf(block, "emphasis").Italic);
        Assert.Equal(default, StyleOf(block, "underlined")); // Notes has no underline: the words, plain
        Assert.Equal(MarkdownNoteConverter.CodeFontFamily, StyleOf(block, "code()").Family);
        Assert.Equal(NoteLinkPolicy.Normalize("https://example.com/n14"), StyleOf(block, "link").Link);
        Assert.Equal(new CharacterStyle(true, false, null, null, null), StyleOf(block, "Small heading")); // h4: bold only
        Assert.Equal("Lecture notes", Convert("<title> Lecture   notes </title><p>x</p>").Title);
    }

    [Fact]
    public void InlineStyles_SizesFamiliesAndAlignment_AreKept()
    {
        var block = Assert.Single(Texts("""
            <p style="text-align: center">centred <span style="font-weight:700">heavy</span> <span style="font-style:italic">slanted</span></p>
            <p align="right">right <span style="font-size:18pt">big</span> <span style="font-size:24px">px</span> <span style="font-family:'No Such Font', monospace">mono</span></p>
            <div style="text-align:left"><p>left</p></div>
            """));
        var formatting = TextBlockFormatting.Resolve(block, out var units);
        var lines = units.Text.Split('\n');
        Assert.Equal(NoteParagraphAlignment.Center, formatting.AlignmentOf(Array.IndexOf(lines, "centred heavy slanted")));
        Assert.Equal(NoteParagraphAlignment.Right, formatting.AlignmentOf(Array.FindIndex(lines, line => line.StartsWith("right", StringComparison.Ordinal))));
        Assert.Equal(NoteParagraphAlignment.Left, formatting.AlignmentOf(Array.IndexOf(lines, "left")));
        Assert.True(StyleOf(block, "heavy").Bold);
        Assert.True(StyleOf(block, "slanted").Italic);
        Assert.Equal(18, StyleOf(block, "big").Points);
        Assert.Equal(18, StyleOf(block, "px").Points); // 24px = 18pt
        Assert.Equal(MarkdownNoteConverter.CodeFontFamily, StyleOf(block, "mono").Family); // an unknown family falls back along the list
    }

    [Fact]
    public void ListsNestedListsTaskItemsQuotesRulesPreAndTables_ReadAsMarkdownImportWritesThem()
    {
        var text = All("""
            <ul><li>first<li>second<ul><li>inner</li></ul></li></ul>
            <ol start="3"><li>three</li><li>four</li></ol>
            <ul><li><input type="checkbox" checked> done</li><li><input type="checkbox"> todo</li></ul>
            <blockquote><p>quoted</p></blockquote>
            <hr>
            <pre>  keep   spaces
            line two</pre>
            <table><thead><tr><th>A</th><th>B</th></tr></thead><tr><td>1</td><td>2</td></tr></table>
            """);
        Assert.Equal(string.Join("\n",
            "• first", "• second", "    ◦ inner", "", "3. three", "4. four", "", "☑ done", "☐ todo", "", "│ quoted", "",
            MarkdownNoteConverter.Rule, "", "  keep   spaces", "line two"), text);
        // The table is a native table, after the text (NoteTableImportTests has the details).
        var blocks = Convert("<pre>x</pre><table><thead><tr><th>A</th><th>B</th></tr></thead><tr><td>1</td><td>2</td></tr></table>").Blocks;
        var table = Assert.IsType<TableNoteBlock>(blocks[^1]);
        Assert.Equal(["A", "B", "1", "2"], table.Cells.Select(Visible));
        var sideHeader = Assert.IsType<TableNoteBlock>(Assert.Single(Convert("<table><tr><th>Head</th><td>cell</td></tr></table>").Blocks));
        Assert.True(StyleOf(sideHeader.Cells.First(), "Head").Bold);
        Assert.False(StyleOf(sideHeader.Cells.Last(), "cell").Bold);
        Assert.Equal(MarkdownNoteConverter.CodeFontFamily, StyleOf(Texts("<pre>x = 1</pre>")[0], "x = 1").Family);
    }

    [Fact]
    public void HebrewAndEnglish_EachReadInTheirOwnDirection()
    {
        var blocks = Texts("<p>English first paragraph</p><p>שלום עולם, פסקה בעברית</p><p>עוד שורה בעברית עם English</p>");
        Assert.Equal(2, blocks.Count); // a new text block where the direction changes, as in Markdown import
        Assert.Equal("English first paragraph", Visible(blocks[0]));
        Assert.Equal("שלום עולם, פסקה בעברית\n\nעוד שורה בעברית עם English", Visible(blocks[1]));
        Assert.True(blocks[1].PreserveBoundaryBefore);
        Assert.Single(Texts("<p dir=\"rtl\">שלום <b>עולם</b> 123</p>")); // dir is not needed: the text decides
    }

    [Fact]
    public void WhitespaceAndEntities_ReadAsABrowserShowsThem()
    {
        Assert.Equal("a & b < c ש ×", All("<p>  a   &amp;\n b &lt; c&nbsp;&#x5E9; &times;  </p>"));
        Assert.Equal("one\ntwo", All("<p>one<br>two</p>"));
        Assert.Equal("“quoted”", All("<p><q>quoted</q></p>"));
    }

    // ------------------------------------------------------------------ links and safety

    [Fact]
    public void OnlyWebLinks_AreLinks()
    {
        var block = Assert.Single(Texts("""
            <p><a href="javascript:alert(1)">script</a> <a href="file:///C:/secret.txt">file</a> <a href="#top">anchor</a> <a href="http://example.com/ok">web</a></p>
            """));
        Assert.Null(StyleOf(block, "script").Link);
        Assert.Null(StyleOf(block, "file").Link);
        Assert.Null(StyleOf(block, "anchor").Link);
        Assert.NotNull(StyleOf(block, "web").Link);
        Assert.DoesNotContain("alert", Visible(block));
    }

    [Fact]
    public void ScriptsStylesFormsFramesAndHiddenContent_AreNeverKept()
    {
        var text = All("""
            <head><style>p { color: red }</style><script>document.write('evil')</script></head>
            <body onload="steal()">
            <p onclick="alert(1)">visible</p>
            <script type="text/javascript">alert("x")</script>
            <iframe src="https://example.com/frame">frame text</iframe>
            <object data="x.swf">object</object><embed src="y">
            <form><input type="text" value="secret"><button>Send</button><select><option>choice</option></select></form>
            <p style="display:none">hidden by style</p><p hidden>hidden attribute</p><span aria-hidden="true">aria</span>
            <noscript>no script</noscript><template><p>template</p></template><svg><text>svg</text></svg>
            </body>
            """);
        Assert.Equal("visible", text);
    }

    [Fact]
    public void Images_OnlyEmbeddedPicturesAreTaken_NothingIsFetchedOrReadFromDisk()
    {
        var result = Convert($"""
            <p>before</p>
            <p><img src="data:image/png;base64,{Png}" alt="a dot"></p>
            <p><img src="https://example.com/remote.png" alt="remote picture"></p>
            <p><img src="C:\Windows\win.ini"> <img src="file:///C:/Users/me/secret.png"> <img src="../up.png" alt=""></p>
            <p><img src="data:image/png;base64,{System.Convert.ToBase64String(Encoding.ASCII.GetBytes("not a picture"))}" alt="fake"></p>
            <p>inline <img src="data:image/png;base64,{Png}" alt="small"> text</p>
            """);
        var image = Assert.Single(result.Blocks.OfType<ImageNoteBlock>());
        Assert.Equal("a dot", image.Title);
        Assert.Equal(System.Convert.FromBase64String(Png), result.Images[image]);
        Assert.Equal(string.Empty, image.AssetFileName); // stored only by the app, through the Notes image store
        var text = string.Join("\n", result.Blocks.OfType<TextNoteBlock>().Select(Visible));
        Assert.Contains("[Image: remote picture]", text);
        Assert.Contains("[Image: win.ini]", text);
        Assert.Contains("[Image: secret.png]", text);
        Assert.Contains("[Image: up.png]", text);
        Assert.Contains("[Image: fake]", text);
        Assert.Contains("inline [Image: small] text", text);
        var remote = result.Blocks.OfType<TextNoteBlock>().First(block => Visible(block).Contains("remote", StringComparison.Ordinal));
        Assert.Equal(NoteLinkPolicy.Normalize("https://example.com/remote.png"), StyleOf(remote, "[Image: remote picture]").Link); // a link to click, never loaded
    }

    [Fact]
    public void TooLargeEmbeddedPictures_AreNotTaken()
    {
        var big = System.Convert.ToBase64String(new byte[HtmlNoteConverter.MaximumImageBytes + 10]);
        var result = Convert($"<p><img src=\"data:image/png;base64,{big}\" alt=\"huge\"></p>");
        Assert.Empty(result.Images);
        Assert.Contains("[Image: huge]", Visible(result.Blocks.OfType<TextNoteBlock>().Single()));
    }

    // ------------------------------------------------------------------ math

    [Fact]
    public void Math_FromKatexMathJaxPandocAndDelimiters_BecomesFormulas()
    {
        var result = Convert("""
            <p>KaTeX <span class="katex"><span class="katex-mathml"><math><semantics><mrow><mi>x</mi></mrow><annotation encoding="application/x-tex">x^2</annotation></semantics></math></span><span class="katex-html" aria-hidden="true">x2</span></span> done</p>
            <p>MathJax <script type="math/tex">\frac{a}{b}</script> and pandoc <span class="math inline">\(\sqrt{y}\)</span> and text \(z_1\) end</p>
            <p>price $5 and $6 stays text</p>
            <script type="math/tex; mode=display">\int_0^1 x\,dx</script>
            """);
        var texts = result.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal("KaTeX ￼ done\n\nMathJax ￼ and pandoc ￼ and text ￼ end\n\nprice $5 and $6 stays text", Visible(texts[0]));
        Assert.Equal(["x^2", @"\frac{a}{b}", @"\sqrt{y}", "z_1"], Formulas(texts[0]));
        Assert.Equal(@"\int_0^1 x\,dx", Assert.Single(result.Blocks.OfType<FormulaNoteBlock>()).Source);
        Assert.Equal("MathML text", Visible(Texts("<p><math><mi>MathML</mi> <mi>text</mi></math></p>").Single())); // no LaTeX: its text
    }

    // ------------------------------------------------------------------ malformed input

    [Theory]
    [InlineData("<p>one<p>two")]
    [InlineData("<b>bold <i>both</b> italic?</i> after")]
    [InlineData("<div><p>unclosed div")]
    [InlineData("</p></div></b>stray end tags")]
    [InlineData("<p>a < b and c > d</p>")]
    [InlineData("<p title='unterminated>text")]
    [InlineData("<!-- unterminated comment <p>x</p>")]
    [InlineData("<script>never closed")]
    [InlineData("<<<>>>< p>")]
    [InlineData("<table><td>cell without row<tr>row<td>x</table>")]
    [InlineData("<ul><li>a<li>b</ol>c")]
    [InlineData("<p>\0 nul and \u0007 bell</p>")]
    public void MalformedHtml_NeverThrows_AndKeepsTheText(string html)
    {
        var result = Convert(html);
        foreach (var block in result.Blocks.OfType<TextNoteBlock>())
        {
            Assert.DoesNotContain('\0', block.Text);
            Assert.True(block.Formatting is null || block.Formatting.Describes(block.Text, block.MathEscapes));
        }
    }

    [Fact]
    public void MalformedHtml_KeepsWordsInOrder()
    {
        Assert.Equal("one\n\ntwo", All("<p>one<p>two"));
        Assert.Equal("bold both italic? after", All("<b>bold <i>both</b> italic?</i> after"));
        Assert.Equal("a < b and c > d", All("<p>a < b and c > d</p>"));
        Assert.Equal("• a\n• bc", All("<ul><li>a<li>b</ol>c")); // a stray </ol> is ignored, as browsers do: "c" stays in the item
    }

    [Fact]
    public void VeryDeepNesting_IsReadWithoutRecursingForever()
    {
        var html = string.Concat(Enumerable.Repeat("<div><span>", 20_000)) + "deep text" + string.Concat(Enumerable.Repeat("</span></div>", 20_000));
        Assert.Contains("deep text", All(html));
    }

    [Fact]
    public void ALongPage_IsSplitIntoModerateTextBlocks_AsMarkdownImportDoes()
    {
        var html = string.Concat(Enumerable.Range(0, 2500).Select(index => $"<p>Paragraph {index} with some words in it.</p>"));
        var blocks = Texts(html);
        Assert.True(blocks.Count > 1);
        Assert.All(blocks, block => Assert.True(block.Text.Length <= MarkdownNoteConverter.BlockCharacters + 200, $"{block.Text.Length}"));
        Assert.Equal("Paragraph 2499 with some words in it.", Visible(blocks[^1]).Split('\n')[^1]);
    }

    // ------------------------------------------------------------------ the file

    [Fact]
    public void Decoding_FollowsTheBomTheMetaCharsetOrUtf8()
    {
        var hebrew = "<p>שלום</p>";
        Assert.Equal(hebrew, HtmlImport.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(hebrew)]));
        Assert.Equal(hebrew, HtmlImport.Decode([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(hebrew)]));
        Assert.Equal(hebrew, HtmlImport.Decode(Encoding.UTF8.GetBytes(hebrew)));
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var legacy = "<meta charset=\"windows-1255\"><p>שלום</p>";
        Assert.Contains("שלום", HtmlImport.Decode(Encoding.GetEncoding(1255).GetBytes(legacy)));
        var httpEquiv = "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1255\"><p>עולם</p>";
        Assert.Contains("עולם", HtmlImport.Decode(Encoding.GetEncoding(1255).GetBytes(httpEquiv)));
        Assert.Equal("<p>caf\u00e9</p>", HtmlImport.Decode([.. Encoding.ASCII.GetBytes("<p>caf"), 0xE9, .. Encoding.ASCII.GetBytes("</p>")])); // not UTF-8: Windows-1252
        Assert.Throws<NoteImportException>(() => HtmlImport.Decode([.. Encoding.ASCII.GetBytes("<p>"), 0, 0, 0]));
    }

    [Fact]
    public async Task TooLargeFilesAndTooMuchText_AreRefused_WithAReason()
    {
        await Assert.ThrowsAsync<NoteImportException>(() => HtmlImport.ConvertAsync(new byte[HtmlImport.MaximumBytes + 1], Options));
        var text = "<p>" + new string('a', HtmlImport.MaximumTextCharacters + 10) + "</p>";
        var exception = await Assert.ThrowsAsync<NoteImportException>(() => HtmlImport.ConvertAsync(Encoding.UTF8.GetBytes(text), Options));
        Assert.Contains("too much text", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledImport_DoesNothing()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtmlImport.ConvertAsync(Encoding.UTF8.GetBytes("<p>x</p>"), Options, cancelled.Token));
    }

    [Fact]
    public void OnlyHtmlFiles_GoToTheHtmlImport()
    {
        Assert.True(HtmlImport.IsHtmlFile(@"C:\x\page.html"));
        Assert.True(HtmlImport.IsHtmlFile(@"C:\x\PAGE.HTM"));
        Assert.False(HtmlImport.IsHtmlFile(@"C:\x\notes.md"));
        Assert.Equal("page", HtmlImport.TitleFor(new HtmlImportResult([], null, new Dictionary<ImageNoteBlock, byte[]>()), @"C:\x\page.html"));
    }
}
