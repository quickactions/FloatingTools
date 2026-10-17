using System.Text.Json;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Notes.Formatting;

/// <summary>N5: the formatting model itself — canonical form, styles, values, fingerprints.</summary>
public sealed class TextFormattingModelTests
{
    internal static TextUnits Prose(string text) => TextUnits.FromProse(text);

    internal static TextUnits Content(string savedText) => TextUnits.From(InlineMathText.Parse(savedText));

    internal static TextFormatting With(TextUnits units, params NoteTextMark[] marks) => TextFormatting.Create(marks, [], units);

    internal static string Describe(TextFormatting formatting) => string.Join(" ", formatting.Marks.Select(mark =>
        $"{mark.Kind}[{mark.Start},{mark.End})" + (mark.Url ?? mark.Family ?? (mark.Points is { } points ? points.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""))));

    // ------------------------------------------------------------------ canonical form

    [Fact]
    public void DifferentKinds_OverlapNaturally()
    {
        var formatting = With(Prose("0123456789ABCDEFGHIJ"), NoteTextMark.Bold(0, 10), NoteTextMark.Italic(5, 10));

        Assert.Equal("bold[0,10) italic[5,15)", Describe(formatting));
        Assert.Equal(new CharacterStyle(Bold: true, Italic: false, null, null, null), formatting.StyleAt(2));
        Assert.Equal(new CharacterStyle(Bold: true, Italic: true, null, null, null), formatting.StyleAt(7));
        Assert.Equal(new CharacterStyle(Bold: false, Italic: true, null, null, null), formatting.StyleAt(12));
        Assert.Equal(CharacterStyle.Plain, formatting.StyleAt(16));
        Assert.Equal([(0, 5), (5, 10), (10, 15), (15, 20)], formatting.Runs(0, 20).Select(run => (run.Start, run.End)));
    }

    [Fact]
    public void SameKind_OverlappingOrTouching_MergesIntoOneRange()
    {
        var formatting = With(Prose("abcdefghijklmnop"), NoteTextMark.Bold(0, 4), NoteTextMark.Bold(2, 4), NoteTextMark.Bold(6, 2), NoteTextMark.Bold(10, 2));

        Assert.Equal("bold[0,8) bold[10,12)", Describe(formatting));
    }

    [Fact]
    public void ValuedKinds_AreDisjoint_TheLaterRangeWins_AndEqualNeighboursJoin()
    {
        var units = Prose(new string('x', 30));
        var formatting = With(units,
            NoteTextMark.FontSize(0, 10, 12),
            NoteTextMark.FontSize(5, 10, 18),     // wins over 5..10
            NoteTextMark.FontSize(15, 5, 18),     // touches the 18pt range: joined
            NoteTextMark.Link(20, 4, "https://a.example/"),
            NoteTextMark.Link(22, 4, "https://b.example/"));

        Assert.Equal("fontSize[0,5)12 fontSize[5,20)18 link[20,22)https://a.example/ link[22,26)https://b.example/", Describe(formatting));
    }

    [Fact]
    public void Ranges_AreClampedToTheContent_AndEmptyOrNegativeOnesDisappear()
    {
        var formatting = With(Prose("hello"),
            NoteTextMark.Bold(-3, 5),
            NoteTextMark.Italic(3, 100),
            NoteTextMark.Bold(4, 0),
            NoteTextMark.Italic(9, 2),
            new NoteTextMark { Kind = NoteTextMark.BoldKind, Start = 1, Length = -4 });

        Assert.Equal("bold[0,2) italic[3,5)", Describe(formatting));
        Assert.Same(TextFormatting.Empty, With(Prose(""), NoteTextMark.Bold(0, 4)));
    }

    [Fact]
    public void Canonical_IsTheSameWhateverTheInputOrder()
    {
        var units = Prose(new string('x', 20));
        var first = With(units, NoteTextMark.Italic(5, 5), NoteTextMark.Bold(0, 3), NoteTextMark.Bold(2, 4));
        var second = With(units, NoteTextMark.Bold(0, 6), NoteTextMark.Italic(5, 5));

        Assert.Equal(first.Marks, second.Marks);
    }

    // ------------------------------------------------------------------ values

    [Theory]
    [InlineData(12.0, 12.0)]
    [InlineData(12.3, 12.5)]
    [InlineData(1.0, 6.0)]          // clamped up
    [InlineData(100000.0, 72.0)]    // a damaged note never asks for an absurd size
    public void FontSizes_AreClampedAndRounded(double points, double expected)
    {
        var formatting = With(Prose("abc"), NoteTextMark.FontSize(0, 3, points));
        Assert.Equal(expected, formatting.StyleAt(1).Points);
        Assert.Equal(expected * 96 / 72, NoteFontSizes.ToDips(points), 6);
    }

    [Theory]
    [InlineData("Georgia", true)]
    [InlineData("Segoe UI", true)]
    [InlineData("דוד", true)]
    [InlineData("Arial, Segoe UI", false)]   // a fallback list
    [InlineData("C:\\fonts\\evil.ttf", false)]
    [InlineData("file:///c:/x#Evil", false)]
    [InlineData(" Georgia", false)]
    [InlineData("", false)]
    public void FontFamilies_AreOnlyPlainNames(string name, bool valid) =>
        Assert.Equal(valid, NoteFontFamilies.IsValidName(name));

    [Theory]
    [InlineData("https://example.com/a?b=c", true)]
    [InlineData("http://example.com", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///c:/x", false)]
    [InlineData("mailto:a@b.c", false)]
    [InlineData("https://exa mple.com", false)]
    [InlineData("https://", false)]
    [InlineData("example.com", false)]
    public void Links_AreHttpOrHttpsOnly(string url, bool supported) =>
        Assert.Equal(supported, NoteLinkPolicy.IsSupported(url));

    [Fact]
    public void UnusableValues_AndUnknownKinds_AreKeptButNeverShown()
    {
        var future = new NoteTextMark { Kind = "underline", Start = 0, Length = 3, Extra = Json("""{ "style": "wavy" }""") };
        var badLink = NoteTextMark.Link(3, 2, "javascript:alert(1)");
        var formatting = With(Prose("abcdefgh"), future, badLink, NoteTextMark.Bold(1, 2));

        Assert.Equal(NoteMarkKind.Unknown, future.Type);
        Assert.Equal(NoteMarkKind.Unknown, badLink.Type);
        Assert.Contains(future, formatting.Marks);
        Assert.Contains(badLink, formatting.Marks);
        Assert.Equal(new CharacterStyle(Bold: true, false, null, null, null), formatting.StyleAt(1));
        Assert.Equal(CharacterStyle.Plain, formatting.StyleAt(4));
        Assert.True(formatting.HasVisibleFormatting);
        Assert.False(With(Prose("abc"), future).HasVisibleFormatting);
    }

    [Fact]
    public void Paragraphs_KeepOnlyRealFormats_WithinTheContent()
    {
        var units = Prose("one\r\ntwo\nthree");
        var formatting = TextFormatting.Create([],
        [
            new NoteParagraphFormat { Index = 0, Align = "center" },
            new NoteParagraphFormat { Index = 1, Align = "auto" },          // the default
            new NoteParagraphFormat { Index = 2, Align = "justify" },       // a newer build's value: kept, shown as Auto
            new NoteParagraphFormat { Index = 9, Align = "right" },         // no such paragraph
        ], units);

        Assert.Equal(3, units.ParagraphCount);
        Assert.Equal([0, 2], formatting.Paragraphs.Select(paragraph => paragraph.Index));
        Assert.Equal(NoteParagraphAlignment.Center, formatting.AlignmentOf(0));
        Assert.Equal(NoteParagraphAlignment.Auto, formatting.AlignmentOf(1));
        Assert.Equal(NoteParagraphAlignment.Auto, formatting.AlignmentOf(2));
    }

    // ------------------------------------------------------------------ units

    [Fact]
    public void Units_CountAFormulaAsOne_AndLineBreaksByLine()
    {
        var units = Content("a $x^{2}$ b\r\nc\nd\re");

        Assert.Equal("a \uFFFC b\r\nc\nd\re", units.Text);
        Assert.True(units.IsFormula(2));
        Assert.False(units.IsBreak(2));
        Assert.Equal([0, 7, 9, 11], units.ParagraphStarts);
        Assert.Equal((0, 5), units.ParagraphRange(0));
        Assert.Equal(0, units.ParagraphOf(6));   // inside "\r\n": still the first line
        Assert.Equal(1, units.ParagraphOf(7));
        Assert.Equal(1, units.BreaksStartingIn(5, 7));
    }

    [Fact]
    public void SavedOffsets_AndUnits_MapBothWays_WhateverTheSavedForm()
    {
        foreach (var saved in new[] { @"ab $x$ cd", @"ab \(x\) cd" })
        {
            var map = SavedUnitMap.From(InlineMathText.Locate(saved));
            Assert.Equal(7, map.Units.Length);
            Assert.Equal(3, map.ToUnit(3));                 // the formula starts at unit 3
            Assert.Equal(4, map.ToUnit(saved.Length - 3));  // just after it
            Assert.Equal(3, map.ToUnit(4));                 // inside its source: the formula's start
            Assert.False(map.IsUnitBoundary(4));
            Assert.Equal(saved.Length, map.ToSaved(7));
        }
    }

    // ------------------------------------------------------------------ fingerprint

    [Fact]
    public void Fingerprint_IdentifiesTheExactTextAndEscapeMode()
    {
        var fingerprint = TextFingerprint.Of("Hello $x$", escapes: false);

        Assert.StartsWith("fnv1a64:", fingerprint);
        Assert.Equal(24, fingerprint.Length);
        Assert.Equal(fingerprint, TextFingerprint.Of("Hello $x$", escapes: false));
        Assert.NotEqual(fingerprint, TextFingerprint.Of("Hello $x$!", escapes: false));
        Assert.NotEqual(fingerprint, TextFingerprint.Of("Hello $x$", escapes: true));
        Assert.NotEqual(TextFingerprint.Of("ab", false), TextFingerprint.Of("ba", false));
        // A stable, documented value other builds can compute: empty text plus a zero escape
        // byte is FNV-1a 64 of one zero byte.
        Assert.Equal("fnv1a64:af63bd4c8601b7df", TextFingerprint.Of("", escapes: false));
    }

    [Fact]
    public void StoredFormatting_DescribesOnlyTheTextItWasWrittenFor()
    {
        var formatting = With(Prose("Hello"), NoteTextMark.Bold(0, 5));
        var stored = NoteTextFormatting.From(formatting, "Hello", escapes: false)!;

        Assert.True(stored.Describes("Hello", false));
        Assert.False(stored.Describes("Hello!", false));     // an older build edited the text
        Assert.False(stored.Describes("Hello", true));
        Assert.Null(NoteTextFormatting.From(TextFormatting.Empty, "Hello", false));
    }

    [Fact]
    public void ReadingManyMarks_UnderOneCoveringEverything_IsRightAndDoesNotScanThemAll()
    {
        // (N8) A long imported note: a family over all of it, and thousands of small runs.
        const int length = 200_000;
        var marks = new List<NoteTextMark> { NoteTextMark.FontFamily(0, length, "Georgia") };
        for (var start = 0; start + 5 <= length; start += 10)
        {
            marks.Add(NoteTextMark.Bold(start, 5));
            if (start % 100 == 0) marks.Add(NoteTextMark.Link(start + 2, 6, $"https://example.com/{start}"));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var formatting = With(Prose(new string('x', length)), [.. marks]);
        var created = watch.ElapsedMilliseconds;

        Assert.Equal(new CharacterStyle(true, false, null, null, "Georgia"), formatting.StyleAt(1000));
        Assert.Equal(new CharacterStyle(true, false, "https://example.com/1000", null, "Georgia"), formatting.StyleAt(1003));
        Assert.Equal(new CharacterStyle(false, false, "https://example.com/1000", null, "Georgia"), formatting.StyleAt(1006));
        Assert.Equal(new CharacterStyle(false, false, null, null, "Georgia"), formatting.StyleAt(1009));
        Assert.Equal(
            [
                new StyleRun(1000, 1002, new CharacterStyle(true, false, null, null, "Georgia")),
                new StyleRun(1002, 1005, new CharacterStyle(true, false, "https://example.com/1000", null, "Georgia")),
                new StyleRun(1005, 1008, new CharacterStyle(false, false, "https://example.com/1000", null, "Georgia")),
                new StyleRun(1008, 1010, new CharacterStyle(false, false, null, null, "Georgia")),
                new StyleRun(1010, 1012, new CharacterStyle(true, false, null, null, "Georgia")),
            ],
            formatting.Runs(1000, 1012));

        // Reading it paragraph by paragraph (what the editor does when it opens the note).
        watch.Restart();
        var runs = 0;
        for (var start = 0; start < length; start += 20) runs += formatting.Runs(start, start + 20).Count;
        watch.Stop();
        Assert.True(runs > 20_000);
        Assert.True(created < 2000 && watch.ElapsedMilliseconds < 2000, $"created {created} ms, read {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void CharacterStyle_PrintsItsOwnValues_NotItsDerivedStyles()
    {
        // (N8) Its WithoutLink is a style too: printing every property never ended, and a
        // failing assertion on a style took the whole test run down with a stack overflow.
        var style = new CharacterStyle(true, false, "https://example.com/", 13.5, "Consolas");

        Assert.Equal("CharacterStyle { Bold = True, Italic = False, Link = https://example.com/, Points = 13.5, Family = Consolas }", style.ToString());
        Assert.Equal("CharacterStyle { Bold = False, Italic = False, Link = , Points = , Family =  }", CharacterStyle.Plain.ToString());
    }

    internal static IReadOnlyDictionary<string, JsonElement> Json(string objectJson)
    {
        using var document = JsonDocument.Parse(objectJson);
        return document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone());
    }
}
