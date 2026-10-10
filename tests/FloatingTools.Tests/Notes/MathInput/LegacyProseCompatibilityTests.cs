using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.MathInput;

/// <summary>
/// Text written before inline math existed must read, save, split, join and export as
/// exactly the text it is: plain text has no escapes.
/// </summary>
public sealed class LegacyProseCompatibilityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    public static TheoryData<string> LegacyProse() => new(
    [
        @"\$", @"\(", @"\)", @"\\$", @"\\(", @"\\\$", @"\\\(", @"\\\\$", @"a\$b", @"a\\$b", @"x \$ y \$ z",
        @"costs \$5 and \\$6", @"regex ^\$\d+\$", @"grep -E '\$HOME\\(x\\)'", @"\(", @"unmatched \( paren", @"\( \)", @"\(\)",
        @"C:\path\something", @"C:\Users\name\$Recycle.Bin", @"\\server\share\file.txt", @"path\", @"trailing \\",
        @"printf(""\n\t\\"")", @"\frac{a}{b} outside any formula", @"\alpha \beta", @"a\\\\$b$",
        "תיקייה C:\\נתיב\\קובץ.txt", "משפט עם \\$ ומחיר \\\\$5 ו-\\( בעברית", "ביטוי רגולרי \\$\\d+\\$ בעברית",
        "line one \\$\nline two \\(\n\\\\$ three", "", "plain text",
    ]);

    [Theory]
    [MemberData(nameof(LegacyProse))]
    public void LegacyPlainText_IsReadAsExactlyItselfAndSavesIdentically(string text)
    {
        var spans = InlineMathText.Parse(text);
        Assert.All(spans, span => Assert.IsType<InlineTextSpan>(span));
        Assert.Equal(text, string.Concat(spans.Cast<InlineTextSpan>().Select(span => span.Text)));

        var saved = InlineMathText.Serialize(spans);
        Assert.Equal(text, saved.Text);
        Assert.False(saved.Escapes);
        Assert.Empty(saved.Inputs);
    }

    [Theory]
    [MemberData(nameof(LegacyProse))]
    public void LegacyPlainText_ExportsToMarkdownLikeBefore(string text)
    {
        var note = new NoteDocument { Title = "T", Blocks = [new TextNoteBlock { Text = text }] };
        var markdown = System.Text.Encoding.UTF8.GetString(NoteMarkdownExporter.Create(note, "T").Content);
        // The behaviour before inline math: every markdown punctuation character escaped, nothing else.
        var expected = string.Concat(text.Replace("\r\n", "\n").Select(character =>
            character is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '<' or '>' or '#' or '+' or '-' or '!' or '|' or '~'
                ? "\\" + character : character.ToString()));
        Assert.Contains(expected.Split('\n')[0], markdown);
    }

    [Theory]
    [InlineData(@"before \$ after")]
    [InlineData(@"a\\$b")]
    [InlineData(@"C:\path\something and \( regex")]
    public void LegacyBlocks_SplitAndJoinWithoutChangingText(string text)
    {
        var editor = new ActiveNoteEditor();
        var target = new TextNoteBlock { Text = text };
        var note = new NoteDocument { Id = Guid.NewGuid(), Blocks = [target] };
        editor.Subscribe(note);

        editor.InsertFormulaIntoText(note, target, text.Length / 2, 0, 50);
        var parts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(text, string.Concat(parts.Select(part => part.Text)));
        Assert.All(parts, part => Assert.False(part.MathEscapes));

        var first = new TextNoteBlock { Text = text };
        var second = new TextNoteBlock { Text = text };
        InlineMathText.Join(first, second);
        Assert.Equal(text + text, first.Text);
        Assert.False(first.MathEscapes);
        Assert.Null(first.MathInputs);
    }

    [Fact]
    public async Task LegacyNotesFile_LoadsAndSavesWithoutAnyNewFieldsOrChangedText()
    {
        var path = Path.Combine(_directory, "notes.json");
        Directory.CreateDirectory(_directory);
        var id = Guid.NewGuid();
        var legacy = $$"""
            {"notes":[{"id":"{{id}}","title":"Old","blocks":[{"$type":"text","id":"{{Guid.NewGuid()}}","text":"regex \\$ and \\\\$5 and C:\\path and \\( x"}]}],"lastOpenedNoteId":"{{id}}"}
            """;
        await File.WriteAllTextAsync(path, legacy);

        var store = new JsonNotesStore(path);
        var state = await store.LoadAsync();
        var block = (TextNoteBlock)state.Notes.Single().Blocks.Single();
        Assert.Equal(@"regex \$ and \\$5 and C:\path and \( x", block.Text);
        Assert.False(block.MathEscapes);
        Assert.Null(block.MathInputs);

        await store.SaveAsync(state);
        var json = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("mathEscapes", json);
        Assert.DoesNotContain("mathInputs", json);
        var again = (TextNoteBlock)(await new JsonNotesStore(path).LoadAsync()).Notes.Single().Blocks.Single();
        Assert.Equal(block.Text, again.Text);
    }

    // ------------------------------------------------------------------ real formulas still work

    [Fact]
    public void RealFormulasInPlainText_AreStillReadBesideLiteralBackslashes()
    {
        var spans = InlineMathText.Parse(@"regex \$ then $x^2$ and C:\dir\ then \(y\) and \\$ end");
        Assert.Equal<InlineMathSpan>(
        [
            new InlineTextSpan(@"regex \$ then "), new InlineFormulaSpan("x^2"), new InlineTextSpan(@" and C:\dir\ then "),
            new InlineFormulaSpan("y"), new InlineTextSpan(@" and \\$ end"),
        ], spans);
    }

    [Theory]
    [InlineData(@"path\", "x^{2}", @"path\\$x^{2}$", true)]   // prose ending in a backslash right before a formula
    [InlineData(@"two\\", "y", @"two\\\\$y$", true)]
    [InlineData(@"cost \$", "x", @"cost \$\(x\)", false)]      // the formula is not directly after a backslash
    [InlineData(@"C:\dir\ ", "x", @"C:\dir\ $x$", false)]
    public void ProseBackslashesBeforeAFormula_OnlyTheDirectCaseNeedsTheMarker(string prose, string latex, string expectedText, bool escapes)
    {
        var saved = InlineMathText.Serialize([new InlineTextSpan(prose), new InlineFormulaSpan(latex)]);
        Assert.Equal(expectedText, saved.Text);
        Assert.Equal(escapes, saved.Escapes);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan(prose), new InlineFormulaSpan(latex)],
            InlineMathText.Parse(saved.Text, saved.Inputs, saved.Escapes));
    }

    [Theory]
    [InlineData("literal $x$ typed after undoing a conversion")]
    [InlineData(@"literal \(x\) text")]
    [InlineData(@"a $5 and $x$ mix, \(")]
    public void ProseThatLooksLikeAFormula_IsMarkedEscapedAndRoundTrips(string prose)
    {
        var saved = InlineMathText.Serialize([new InlineTextSpan(prose)]);
        Assert.True(saved.Escapes);
        var parsed = InlineMathText.Parse(saved.Text, saved.Inputs, saved.Escapes);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan(prose)], parsed);
        // Read as plain text (an older build, or a block without the marker) nothing is lost.
        Assert.False(string.IsNullOrEmpty(saved.Text));
    }

    [Fact]
    public async Task EscapedBlocks_RoundTripThroughNotesJsonAndSurviveOlderBuilds()
    {
        var path = Path.Combine(_directory, "notes.json");
        var saved = InlineMathText.Serialize([new InlineTextSpan("see $x$ literally and "), new InlineFormulaSpan("y")]);
        Assert.True(saved.Escapes);
        var note = new NoteDocument { Id = Guid.NewGuid(), Title = "E", Blocks = [new TextNoteBlock { Text = saved.Text, MathInputs = null, MathEscapes = saved.Escapes }] };
        await new JsonNotesStore(path).SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });

        var json = await File.ReadAllTextAsync(path);
        Assert.Contains("\"mathEscapes\": true", json);
        var block = (TextNoteBlock)(await new JsonNotesStore(path).LoadAsync()).Notes.Single().Blocks.Single();
        Assert.True(block.MathEscapes);
        Assert.Equal<InlineMathSpan>([new InlineTextSpan("see $x$ literally and "), new InlineFormulaSpan("y")],
            InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes));
    }

    [Fact]
    public void JoiningAnEscapedBlockWithPlainText_KeepsEachSidesMeaning()
    {
        var escaped = InlineMathText.Serialize([new InlineTextSpan("literal $x$ ")]);
        var left = new TextNoteBlock { Text = escaped.Text, MathEscapes = escaped.Escapes };
        var right = new TextNoteBlock { Text = @"C:\path\ and \$ and $y$" };

        InlineMathText.Join(left, right);

        Assert.True(left.MathEscapes);
        Assert.Equal<InlineMathSpan>(
            [new InlineTextSpan("literal $x$ C:\\path\\ and \\$ and "), new InlineFormulaSpan("y")],
            InlineMathText.Parse(left.Text, left.MathInputs, left.MathEscapes));
    }

    [Fact]
    public void SplittingAnEscapedBlock_KeepsTheMarkerOnBothParts()
    {
        var editor = new ActiveNoteEditor();
        var escaped = InlineMathText.Serialize([new InlineTextSpan("literal $x$ one "), new InlineFormulaSpan("y"), new InlineTextSpan(" two")]);
        var target = new TextNoteBlock { Text = escaped.Text, MathEscapes = true, MathInputs = escaped.Inputs.Count > 0 ? escaped.Inputs.ToList() : null };
        var note = new NoteDocument { Id = Guid.NewGuid(), Blocks = [target] };
        editor.Subscribe(note);

        editor.InsertFormulaIntoText(note, target, escaped.Text.IndexOf(" two", StringComparison.Ordinal), 0, 50);

        var parts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.Equal(2, parts.Count);
        Assert.All(parts, part => Assert.True(part.MathEscapes));
        Assert.True(((TextNoteBlock)editor.CloneBlock(parts[0])).MathEscapes);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
