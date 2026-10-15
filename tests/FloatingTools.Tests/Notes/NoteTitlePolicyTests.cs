using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.Tests.Notes;

public sealed class NoteTitlePolicyTests
{
    [Fact]
    public void ResolveTitle_LeavesManualTitleUntouched() =>
        Assert.Equal("Chosen title", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Title = "Chosen title", HasManualTitle = true,
            Blocks = [new TextNoteBlock { Text = "automatic text" }]
        }));

    [Fact]
    public void ResolveTitle_LeavesManualTitleWithTrailingPunctuationUntouched() =>
        Assert.Equal("Meeting notes,", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Title = "Meeting notes,", HasManualTitle = true,
            Blocks = [new TextNoteBlock { Text = "automatic text" }]
        }));

    [Theory]
    [InlineData("one two three four five", "one two three four five")]
    [InlineData("לסיים את הפרויקט היום בבוקר", "לסיים את הפרויקט היום בבוקר")]
    [InlineData("hello שלום", "hello שלום")]
    [InlineData("First line\nsecond line", "First line")]
    [InlineData("\n\n   \nAfter blank lines", "After blank lines")]
    public void ResolveTitle_UsesTheFirstMeaningfulLineOfText(string text, string expected) =>
        Assert.Equal(expected, NoteTitlePolicy.ResolveTitle(Note(text)));

    [Fact]
    public void ResolveTitle_TakesTheFirstBlockWithATitle_InDocumentOrder_WithoutJoiningBlocks()
    {
        Assert.Equal("first second", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new TextNoteBlock { Text = "first second" }, new TextNoteBlock { Text = "third fourth fifth" }]
        }));
        Assert.Equal("Later text", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new TextNoteBlock { Text = "  \n" }, new ImageNoteBlock { AssetFileName = "a.png" }, new TextNoteBlock { Text = "Later text" }]
        }));
    }

    // ------------------------------------------------------------------ inline formulas

    [Fact]
    public void AnInlineFormula_ReadsAsTheUserTypedIt_NeverAsItsSavedForm()
    {
        var note = new NoteDocument
        {
            Blocks = [new TextNoteBlock
            {
                Text = @"Area $\frac{a}{b}$ total",
                MathInputs = [new InlineMathInput(@"\frac{a}{b}", "a/b")]
            }]
        };
        Assert.Equal("Area a/b total", NoteTitlePolicy.ResolveTitle(note));
    }

    [Theory]
    [InlineData(@"Area $\frac{a}{b}$ total", @"Area \frac{a}{b} total")]   // no original input: its LaTeX
    [InlineData(@"Speed \(v=d/t\) today", "Speed v=d/t today")]          // the other delimiters
    [InlineData("$x^2$", "x^2")]                                          // a formula alone
    [InlineData("Price 5$", "Price 5$")]                                   // a plain dollar is prose
    public void AnInlineFormula_WithoutAnOriginalInput_ReadsAsItsLatex_WithoutDelimiters(string text, string expected) =>
        Assert.Equal(expected, NoteTitlePolicy.ResolveTitle(Note(text)));

    [Fact]
    public void AnEscapedDollar_ReadsAsADollar_NeverAsBackslashDollar()
    {
        var note = new NoteDocument
        {
            Blocks = [new TextNoteBlock { Text = @"Cost \$5 and $x$", MathEscapes = true }]
        };
        var title = NoteTitlePolicy.ResolveTitle(note);
        Assert.Equal("Cost $5 and x", title);
        Assert.DoesNotContain(@"\$", title);
    }

    [Fact]
    public void AFormulaOnTheSecondLine_NeverLeaksIntoTheFirstLinesTitle() =>
        Assert.Equal("Notes", NoteTitlePolicy.ResolveTitle(Note("Notes\n$x^2$ and more")));

    // ------------------------------------------------------------------ other blocks

    [Fact]
    public void AFormulaBlock_GivesItsSource() =>
        Assert.Equal(@"E = mc^2", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new FormulaNoteBlock { Source = "E = mc^2" }, new TextNoteBlock { Text = "after" }]
        }));

    [Fact]
    public void AnImage_GivesItsOwnTitle_ElseTheNoteIsAnImageNote()
    {
        Assert.Equal("Whiteboard", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new ImageNoteBlock { AssetFileName = "image.png", Title = "Whiteboard" }]
        }));
        Assert.Equal("Image note", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new ImageNoteBlock { AssetFileName = "image.png" }, new TextNoteBlock { Text = "  " }]
        }));
    }

    [Fact]
    public void AnEmptyNote_IsUntitled()
    {
        Assert.Equal("Untitled note", NoteTitlePolicy.ResolveTitle(new NoteDocument()));
        Assert.Equal("Untitled note", NoteTitlePolicy.ResolveTitle(Note("  \r\n ")));
    }

    [Fact]
    public void ResolveTitle_UsesCustomNameForLinkOnlyNote() =>
        Assert.Equal("Project home", NoteTitlePolicy.ResolveTitle(Links("https://example.test", "Project home")));

    [Fact]
    public void ResolveTitle_UsesUrlHostWhenLinkHasNoCustomName()
    {
        Assert.Equal("example.test", NoteTitlePolicy.ResolveTitle(Links("https://example.test/path", "https://example.test/path")));
        Assert.Equal("example.test", NoteTitlePolicy.ResolveTitle(Links("https://example.test/path", "")));
    }

    [Fact]
    public void ResolveTitle_FollowsDocumentOrder_ALinkBeforeTheTextGivesTheTitle() =>
        Assert.Equal("Link title", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new LinkListNoteBlock { Items = [new NoteLinkItem { Url = "https://example.test", DisplayName = "Link title" }] }, new TextNoteBlock { Text = "Text after" }]
        }));

    // ------------------------------------------------------------------ future blocks

    private sealed class ImportedDocumentBlock : NoteBlock
    {
        public string FileName { get; set; } = string.Empty;
    }

    [Fact]
    public void ANewBlockType_PlugsInItsOwnTitleSource()
    {
        Assert.Equal("Untitled note", NoteTitlePolicy.ResolveTitle(new NoteDocument { Blocks = [new ImportedDocumentBlock { FileName = "Report.pdf" }] }));
        NoteTitlePolicy.Register<ImportedDocumentBlock>(block => block.FileName);
        Assert.Equal("Report.pdf", NoteTitlePolicy.ResolveTitle(new NoteDocument
        {
            Blocks = [new ImportedDocumentBlock { FileName = "Report.pdf" }, new TextNoteBlock { Text = "body" }]
        }));
    }

    private static NoteDocument Note(string text) => new() { Blocks = [new TextNoteBlock { Text = text }] };

    private static NoteDocument Links(string url, string name) => new()
    {
        Blocks = [new LinkListNoteBlock { Items = [new NoteLinkItem { Url = url, DisplayName = name }] }]
    };
}
