using FloatingTools.App.Notes.Formatting;
using static FloatingTools.Tests.Notes.Formatting.TextFormattingModelTests;

namespace FloatingTools.Tests.Notes.Formatting;

/// <summary>N5: how formatting follows editing, and the formatting operations.</summary>
public sealed class TextFormattingEditTests
{
    private const string Digits = "0123456789";

    // Applies one edit described by its result text (and the caret after it, as editors know).
    private static TextFormatting Edit(TextFormatting formatting, string before, int start, int removed, string inserted,
        TextFormatting? pasted = null, CharacterStyle? pending = null)
    {
        var after = before[..start] + inserted + before[(start + removed)..];
        return TextFormattingEdits.ApplyEdit(formatting, Prose(before), Prose(after), new TextEdit(start, removed, inserted.Length), pasted, pending);
    }

    private static TextFormatting Bold37() => With(Prose(Digits), NoteTextMark.Bold(3, 4));

    // ------------------------------------------------------------------ insert

    [Theory]
    [InlineData(1, "bold[4,8)")]   // before the mark: it moves
    [InlineData(5, "bold[3,8)")]   // inside: it grows
    [InlineData(3, "bold[4,8)")]   // at its start: typed after plain text, so plain
    [InlineData(7, "bold[3,8)")]   // at its end: continues the bold before it
    [InlineData(9, "bold[3,7)")]   // after it
    public void Insert_AroundABoldRange(int at, string expected) =>
        Assert.Equal(expected, Describe(Edit(Bold37(), Digits, at, 0, "X")));

    [Theory]
    [InlineData(3, "link[4,8)https://a.example/")]
    [InlineData(5, "link[3,8)https://a.example/")]
    [InlineData(7, "link[3,7)https://a.example/")]  // never extended at its end
    public void Insert_AroundALink_OnlyInsideExtendsIt(int at, string expected) =>
        Assert.Equal(expected, Describe(Edit(With(Prose(Digits), NoteTextMark.Link(3, 4, "https://a.example/")), Digits, at, 0, "X")));

    [Fact]
    public void Insert_AtTheStartOfAParagraph_TakesItsFirstCharacter()
    {
        const string text = "ab\ncd";
        var formatting = With(Prose(text), NoteTextMark.Bold(3, 2));
        Assert.Equal("bold[3,6)", Describe(Edit(formatting, text, 3, 0, "X")));
    }

    [Fact]
    public void Enter_AtTheEndOfABoldLine_KeepsTypingBold()
    {
        var formatting = With(Prose("ab"), NoteTextMark.Bold(0, 2));
        var afterEnter = Edit(formatting, "ab", 2, 0, "\r\n");
        Assert.Equal("bold[0,4)", Describe(afterEnter)); // the line break carries the bold

        var typed = TextFormattingEdits.ApplyEdit(afterEnter, Prose("ab\r\n"), Prose("ab\r\nx"), new TextEdit(4, 0, 1));
        Assert.Equal("bold[0,5)", Describe(typed));
    }

    [Fact]
    public void Insert_InAnEmptyParagraph_TakesTheLineBreakBeforeIt()
    {
        const string text = "ab\n\ncd";
        var formatting = With(Prose(text), NoteTextMark.Italic(0, 3));
        Assert.Equal("italic[0,4)", Describe(Edit(formatting, text, 3, 0, "x")));
    }

    [Fact]
    public void Insert_IntoEmptyContent_IsPlain_AtTheStartOfABoldParagraph_IsBold()
    {
        Assert.Same(TextFormatting.Empty, Edit(TextFormatting.Empty, "", 0, 0, "hello"));
        var formatting = With(Prose("ab"), NoteTextMark.Bold(0, 2));
        Assert.Equal("bold[0,4)", Describe(Edit(formatting, "ab", 0, 0, "xy")));
    }

    [Fact]
    public void PendingStyle_DecidesWhatTypedTextGets()
    {
        var off = Edit(Bold37(), Digits, 7, 0, "X", pending: CharacterStyle.Plain);
        Assert.Equal("bold[3,7)", Describe(off));

        var on = Edit(TextFormatting.Empty, Digits, 2, 0, "XY", pending: new CharacterStyle(Bold: false, Italic: true, null, 14, null));
        Assert.Equal("italic[2,4) fontSize[2,4)14", Describe(on));
    }

    // ------------------------------------------------------------------ delete

    [Theory]
    [InlineData(0, 2, "bold[1,5)")]   // before
    [InlineData(4, 2, "bold[3,5)")]   // inside
    [InlineData(1, 4, "bold[1,3)")]   // across its start
    [InlineData(5, 4, "bold[3,5)")]   // across its end
    [InlineData(2, 6, "")]            // all of it
    [InlineData(8, 2, "bold[3,7)")]   // after
    public void Delete_AroundABoldRange(int start, int removed, string expected) =>
        Assert.Equal(expected, Describe(Edit(Bold37(), Digits, start, removed, "")));

    // ------------------------------------------------------------------ replace

    [Fact]
    public void Replace_TypesWithTheFormattingOfTheFirstReplacedCharacter()
    {
        Assert.Equal("bold[3,8)", Describe(Edit(Bold37(), Digits, 4, 2, "XYZ")));   // inside bold: stays bold
        Assert.Equal("bold[2,5)", Describe(Edit(Bold37(), Digits, 1, 3, "Q")));     // starting in plain text: plain
        Assert.Equal("bold[3,5)", Describe(Edit(Bold37(), Digits, 3, 4, "XY")));    // the whole bold word: still bold
    }

    [Fact]
    public void Replace_KeepsALinkOnlyWhenItContinuesOnBothSides()
    {
        var link = With(Prose(Digits), NoteTextMark.Link(3, 4, "https://a.example/"));
        Assert.Equal("link[3,7)https://a.example/", Describe(Edit(link, Digits, 4, 2, "XY")));
        Assert.Equal("", Describe(Edit(link, Digits, 3, 4, "XY")));                // the whole link text replaced
        Assert.Equal("link[5,8)https://a.example/", Describe(Edit(link, Digits, 3, 1, "XY")));   // its first character replaced
    }

    [Fact]
    public void Paste_BringsItsOwnFormatting_RebasedToWhereItLands()
    {
        var pasted = With(Prose("ABC"), NoteTextMark.Italic(1, 2));
        var result = Edit(Bold37(), Digits, 5, 0, "ABC", pasted: pasted);
        // The paste is inside the bold range: the range grows around it, but the pasted text is
        // only what it brought (italic), not bold.
        Assert.Equal("bold[3,5) italic[6,8) bold[8,10)", Describe(result));
    }

    [Fact]
    public void MultilineEdit_MovesFormattingPastTheNewLines()
    {
        var formatting = With(Prose("aaa\nbbb"), NoteTextMark.Bold(4, 3));
        var result = Edit(formatting, "aaa\nbbb", 1, 1, "x\ny\nz");
        Assert.Equal("bold[8,11)", Describe(result));
    }

    // ------------------------------------------------------------------ paragraphs

    private static TextFormatting Aligned(string text, params (int Index, NoteParagraphAlignment Alignment)[] paragraphs) =>
        TextFormatting.Create([], paragraphs.Select(paragraph => new NoteParagraphFormat
            { Index = paragraph.Index, Align = NoteParagraphFormat.Format(paragraph.Alignment) }), Prose(text));

    private static string Alignments(TextFormatting formatting, string text) =>
        string.Join(",", Enumerable.Range(0, Prose(text).ParagraphCount).Select(index => formatting.AlignmentOf(index)));

    [Fact]
    public void Enter_SplitsAParagraph_BothPartsKeepItsAlignment()
    {
        var formatting = Aligned("aa\nbb", (1, NoteParagraphAlignment.Center));
        var result = Edit(formatting, "aa\nbb", 4, 0, "\n");
        Assert.Equal("Auto,Center,Center", Alignments(result, "aa\nb\nb"));
    }

    [Fact]
    public void DeletingALineBreak_JoinsIntoTheFirstParagraph()
    {
        var formatting = Aligned("aa\nbb", (0, NoteParagraphAlignment.Left), (1, NoteParagraphAlignment.Center));
        Assert.Equal("Left", Alignments(Edit(formatting, "aa\nbb", 2, 1, ""), "aabb"));
    }

    [Fact]
    public void DeletingAnEmptyLine_OrAWholeLine_KeepsTheFollowingParagraph()
    {
        var empty = Aligned("\nbb", (0, NoteParagraphAlignment.Right), (1, NoteParagraphAlignment.Center));
        Assert.Equal("Center", Alignments(Edit(empty, "\nbb", 0, 1, ""), "bb"));

        var lines = Aligned("aa\nbb\ncc", (1, NoteParagraphAlignment.Center), (2, NoteParagraphAlignment.Right));
        Assert.Equal("Auto,Right", Alignments(Edit(lines, "aa\nbb\ncc", 3, 3, ""), "aa\ncc"));
    }

    [Fact]
    public void Paste_OfLines_GivesEachNewLineThePastedAlignment()
    {
        var destination = Aligned("xy", (0, NoteParagraphAlignment.Left));
        var pasted = TextFormatting.Create([], [new NoteParagraphFormat { Index = 1, Align = "center" }], Prose("A\nB"));
        var result = Edit(destination, "xy", 1, 0, "A\nB", pasted: pasted);
        Assert.Equal("Left,Center", Alignments(result, "xA\nBy"));
    }

    // ------------------------------------------------------------------ formulas

    [Fact]
    public void FormulaConversion_TheFormulaTakesTheFormattingOfTheWordItReplaces()
    {
        var before = Prose("x sqrt9 y");
        var formatting = With(before, NoteTextMark.Bold(2, 6)); // "sqrt9 "
        var after = Content("x $\\sqrt{9}$ y");
        var result = TextFormattingEdits.ApplyEdit(formatting, before, after, new TextEdit(2, 5, 1));
        Assert.Equal("bold[2,4)", Describe(result));
        Assert.True(after.IsFormula(2));
    }

    [Fact]
    public void FormulaToText_TheTextTakesTheFormulasFormatting()
    {
        var before = Content("a $x^2$ b");
        var formatting = With(before, NoteTextMark.Italic(2, 1));
        var result = TextFormattingEdits.ApplyEdit(formatting, before, Prose("a x^2 b"), new TextEdit(2, 1, 3));
        Assert.Equal("italic[2,5)", Describe(result));
    }

    [Fact]
    public void BesideAFormula_TypingFollowsTheUnitBeforeIt()
    {
        var units = Content("ab$x$cd");
        var formatting = With(units, NoteTextMark.Bold(0, 2));     // "ab" only, not the formula
        var beforeFormula = TextFormattingEdits.ApplyEdit(formatting, units, Content("abX$x$cd"), new TextEdit(2, 0, 1));
        var afterFormula = TextFormattingEdits.ApplyEdit(formatting, units, Content("ab$x$Xcd"), new TextEdit(3, 0, 1));
        Assert.Equal("bold[0,3)", Describe(beforeFormula));
        Assert.Equal("bold[0,2)", Describe(afterFormula));
    }

    [Fact]
    public void ARangeAcrossAFormula_CoversItAsOneUnit_AndNeverSplitsIt()
    {
        var units = Content("a $x$ b");
        var formatting = TextFormattingEdits.ToggleBold(TextFormatting.Empty, units, 0, units.Length);
        Assert.Equal("bold[0,5)", Describe(formatting));
        Assert.Single(formatting.Runs(0, units.Length));
    }

    // ------------------------------------------------------------------ blocks

    [Fact]
    public void Slice_KeepsWhatIsInsideRebased()
    {
        Assert.Equal("bold[3,5)", Describe(TextFormattingEdits.Slice(Bold37(), Prose(Digits), 0, 5)));
        Assert.Equal("bold[0,2)", Describe(TextFormattingEdits.Slice(Bold37(), Prose(Digits), 5, 10)));
        Assert.Equal("", Describe(TextFormattingEdits.Slice(Bold37(), Prose(Digits), 8, 10)));
    }

    [Fact]
    public void Concat_MovesTheSecondAfterTheFirst_AndJoinsAcrossTheSeam()
    {
        var first = With(Prose("ab"), NoteTextMark.Bold(0, 2));
        var second = With(Prose("cd"), NoteTextMark.Bold(0, 1), NoteTextMark.Italic(1, 1));
        Assert.Equal("bold[0,3) italic[3,4)", Describe(TextFormattingEdits.Concat(first, Prose("ab"), second, Prose("cd"))));
    }

    [Fact]
    public void Concat_TheSeamParagraphIsTheFirstsUnlessThatWasEmpty()
    {
        var first = Aligned("aa\nbb", (1, NoteParagraphAlignment.Center));
        var second = Aligned("cc\ndd", (0, NoteParagraphAlignment.Right), (1, NoteParagraphAlignment.Left));
        var joined = TextFormattingEdits.Concat(first, Prose("aa\nbb"), second, Prose("cc\ndd"));
        Assert.Equal("Auto,Center,Left", Alignments(joined, "aa\nbbcc\ndd"));

        var endsWithBreak = Aligned("aa\n", (0, NoteParagraphAlignment.Center));
        var next = Aligned("bb", (0, NoteParagraphAlignment.Right));
        Assert.Equal("Center,Right", Alignments(TextFormattingEdits.Concat(endsWithBreak, Prose("aa\n"), next, Prose("bb")), "aa\nbb"));
    }

    [Fact]
    public void SplitThenJoin_GivesTheOriginalFormattingBack()
    {
        var units = Prose("Hello brave new world");
        var formatting = With(units, NoteTextMark.Bold(3, 10), NoteTextMark.Link(6, 5, "https://a.example/"));
        var first = TextFormattingEdits.Slice(formatting, units, 0, 8);
        var second = TextFormattingEdits.Slice(formatting, units, 8, units.Length);
        var joined = TextFormattingEdits.Concat(first, units.Slice(0, 8), second, units.Slice(8, units.Length));
        Assert.Equal(formatting.Marks, joined.Marks);
    }

    // ------------------------------------------------------------------ operations

    [Fact]
    public void ToggleBold_AddsOverMixed_RemovesWhenAllBold()
    {
        var units = Prose(Digits);
        var mixed = TextFormattingEdits.ToggleBold(Bold37(), units, 0, 10);
        Assert.Equal("bold[0,10)", Describe(mixed));
        Assert.Equal("", Describe(TextFormattingEdits.ToggleBold(mixed, units, 0, 10)));
        Assert.Equal("bold[3,4) bold[6,7)", Describe(TextFormattingEdits.ToggleBold(Bold37(), units, 4, 6)));
        Assert.Equal(Bold37().Marks, TextFormattingEdits.ToggleBold(Bold37(), units, 5, 5).Marks); // an empty range changes nothing
    }

    [Fact]
    public void ToggleBold_FormulasAndLineBreaksNeverDecide()
    {
        var units = Content("ab $x$\ncd"); // "ab " + formula + "\n" + "cd"
        var formatting = With(units, NoteTextMark.Bold(0, 3), NoteTextMark.Bold(5, 2)); // all prose, not the formula or break
        var toggled = TextFormattingEdits.ToggleBold(formatting, units, 0, units.Length);
        Assert.Equal("", Describe(toggled));
    }

    [Fact]
    public void SetLink_ReplacesLinksInsideTheRange_AndCutsThoseReachingIn()
    {
        var units = Prose(new string('x', 20));
        var formatting = With(units, NoteTextMark.Link(0, 6, "https://old.example/"), NoteTextMark.Link(12, 4, "https://inner.example/"));
        var linked = TextFormattingEdits.SetLink(formatting, units, 4, 18, "https://new.example/");
        Assert.Equal("link[0,4)https://old.example/ link[4,18)https://new.example/", Describe(linked));
        Assert.Same(formatting, TextFormattingEdits.SetLink(formatting, units, 4, 18, "javascript:alert(1)"));
    }

    [Fact]
    public void RemoveLink_AtACaretInsideALink_RemovesThatWholeLink()
    {
        var units = Prose("see this link here");
        var formatting = With(units, NoteTextMark.Link(4, 9, "https://a.example/"), NoteTextMark.Bold(0, 3));
        Assert.Equal("bold[0,3)", Describe(TextFormattingEdits.RemoveLink(formatting, units, 6, 6)));
        Assert.Equal("bold[0,3) link[4,6)https://a.example/ link[8,13)https://a.example/",
            Describe(TextFormattingEdits.RemoveLink(formatting, units, 6, 8)));
    }

    [Fact]
    public void FontSizeAndFamily_SetClampAndClear()
    {
        var units = Prose(Digits);
        var sized = TextFormattingEdits.SetFontSize(TextFormatting.Empty, units, 2, 5, 999);
        Assert.Equal("fontSize[2,5)72", Describe(sized));
        Assert.Equal("", Describe(TextFormattingEdits.SetFontSize(sized, units, 0, 10, null)));
        Assert.Same(sized, TextFormattingEdits.SetFontSize(sized, units, 0, 10, double.NaN));

        var family = TextFormattingEdits.SetFontFamily(TextFormatting.Empty, units, 0, 4, " Georgia ");
        Assert.Equal("fontFamily[0,4)Georgia", Describe(family));
        Assert.Same(family, TextFormattingEdits.SetFontFamily(family, units, 0, 4, "a,b"));
    }

    [Fact]
    public void SetAlignment_AlignsEveryTouchedParagraph_AndAutoClearsIt()
    {
        var units = Prose("one\ntwo\nthree");
        var aligned = TextFormattingEdits.SetAlignment(TextFormatting.Empty, units, 1, 5, NoteParagraphAlignment.Center);
        Assert.Equal("Center,Center,Auto", Alignments(aligned, "one\ntwo\nthree"));
        var caret = TextFormattingEdits.SetAlignment(aligned, units, 10, 10, NoteParagraphAlignment.Right);
        Assert.Equal("Center,Center,Right", Alignments(caret, "one\ntwo\nthree"));
        Assert.Empty(TextFormattingEdits.SetAlignment(caret, units, 0, 13, NoteParagraphAlignment.Auto).Paragraphs);
    }

    [Fact]
    public void State_ReportsOnOffAndMixed()
    {
        var units = Prose(Digits);
        var formatting = With(units, NoteTextMark.Bold(0, 5), NoteTextMark.FontSize(0, 10, 14), NoteTextMark.Link(0, 3, "https://a.example/"));
        var mixed = TextFormattingEdits.StateOf(formatting, units, 2, 8);
        Assert.Null(mixed.Bold);
        Assert.False(mixed.Italic);
        Assert.Equal(14, mixed.Points);
        Assert.True(mixed.HasLink);
        Assert.Null(mixed.Link);

        var caret = TextFormattingEdits.StateOf(formatting, units, 2, 2);
        Assert.True(caret.Bold);
        Assert.Equal("https://a.example/", caret.Link);
    }

    // ------------------------------------------------------------------ unknown data

    [Fact]
    public void UnknownMarks_MoveWithTheText_ButNeverGrowAtTheirEdges()
    {
        var future = new NoteTextMark { Kind = "highlight", Start = 2, Length = 3 };
        var formatting = With(Prose(Digits), future);
        Assert.Equal("highlight[2,5)", Describe(Edit(formatting, Digits, 5, 0, "X")));
        Assert.Equal("highlight[2,6)", Describe(Edit(formatting, Digits, 3, 0, "X")));
        Assert.Equal("highlight[3,6)", Describe(Edit(formatting, Digits, 2, 0, "X")));
        Assert.Equal("highlight[2,3)", Describe(Edit(formatting, Digits, 3, 4, "")));
    }

    [Fact]
    public void TopLevelPropertiesOfANewerBuild_SurviveFormattingButNotTextEdits()
    {
        var units = Prose(Digits);
        var formatting = TextFormatting.Create([NoteTextMark.Bold(0, 2)], [], units, Json("""{ "theme": 3 }"""));
        Assert.NotNull(TextFormattingEdits.ToggleItalic(formatting, units, 0, 4).RootExtra);
        Assert.Null(Edit(formatting, Digits, 1, 0, "X").RootExtra);
    }

    // ------------------------------------------------------------------ locating edits

    [Theory]
    [InlineData("aa", "aaa", 2, 1, 0, 1)]   // typed between two identical characters
    [InlineData("aa", "a", 0, 0, 1, 0)]     // Backspace deleting the first
    [InlineData("aa", "a", 1, 1, 1, 0)]     // Delete deleting the second
    [InlineData("abc", "axc", 2, 1, 1, 1)]  // typed over a selection
    [InlineData("abc", "abc\r\n", 5, 3, 0, 2)]
    public void Infer_UsesTheCaretToLocateTheEdit(string before, string after, int caret, int start, int removed, int inserted) =>
        Assert.Equal(new TextEdit(start, removed, inserted), TextEdit.Infer(Prose(before), Prose(after), caret));

    [Fact]
    public void Infer_WithoutAUsableCaret_TakesTheSmallestEdit()
    {
        Assert.Equal(new TextEdit(2, 0, 1), TextEdit.Infer(Prose("aa"), Prose("aaa")));
        Assert.Equal(new TextEdit(1, 1, 1), TextEdit.Infer(Prose("abc"), Prose("axc"), caretAfter: 99));
        Assert.True(new TextEdit(1, 1, 1).Fits(Prose("abc"), Prose("axc")));
        Assert.False(new TextEdit(0, 1, 1).Fits(Prose("abc"), Prose("axc")));
    }
}
