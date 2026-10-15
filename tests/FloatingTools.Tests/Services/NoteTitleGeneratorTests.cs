using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class NoteTitleGeneratorTests
{
    [Fact]
    public void EmptyContent_ReturnsUntitledNote() =>
        Assert.Equal("Untitled note", NoteTitleGenerator.Generate(" \r\n "));

    [Theory]
    [InlineData("one two three four five six", "one two three four five six")]
    [InlineData("לסיים את הפרויקט היום בבוקר מוקדם", "לסיים את הפרויקט היום בבוקר מוקדם")]
    [InlineData("  Shopping   list\tfor  today ", "Shopping list for today")]
    [InlineData("Meeting עם דנה at 10", "Meeting עם דנה at 10")]
    public void Generate_UsesTheWholeFirstLine_WhitespaceNormalized(string content, string expected) =>
        Assert.Equal(expected, NoteTitleGenerator.Generate(content));

    [Theory]
    [InlineData("Groceries\nmilk eggs bread", "Groceries")]
    [InlineData("\r\n  \n...\nSecond line wins", "Second line wins")]
    [InlineData("כותרת\r\nשורה שנייה", "כותרת")]
    public void Generate_TakesTheFirstMeaningfulLine_AndNeverLeaksIntoTheNext(string content, string expected) =>
        Assert.Equal(expected, NoteTitleGenerator.Generate(content));

    [Fact]
    public void Generate_CutsALongLineAtAWordBoundary_WithinTheMaximum()
    {
        var line = "The quarterly planning meeting covers budgets, hiring and the roadmap for next year";
        var title = NoteTitleGenerator.Generate(line);
        Assert.True(title.Length <= NoteTitleGenerator.MaximumTitleLength, title);
        Assert.EndsWith("…", title);
        Assert.StartsWith(title[..^1], line);
        Assert.Equal(' ', line[title.Length - 1]);           // the cut fell on a space
        Assert.Equal("The quarterly planning meeting covers budgets, hiring and…", title);

        var hebrew = string.Join(' ', Enumerable.Repeat("פגישה", 20));
        var hebrewTitle = NoteTitleGenerator.Generate(hebrew);
        Assert.True(hebrewTitle.Length <= NoteTitleGenerator.MaximumTitleLength);
        Assert.DoesNotContain("פגיש…", hebrewTitle);        // whole words only
    }

    [Fact]
    public void Generate_AnExactlyMaximumLine_IsKeptWhole() =>
        Assert.Equal(new string('a', 60), NoteTitleGenerator.Generate(new string('a', 60)));

    [Fact]
    public void Generate_OneVeryLongWord_IsCutAtTheMaximum()
    {
        var title = NoteTitleGenerator.Generate(new string('a', 100));
        Assert.Equal(NoteTitleGenerator.MaximumTitleLength, title.Length);
        Assert.EndsWith("…", title);
    }

    [Fact]
    public void Generate_NeverCutsASurrogatePairInHalf()
    {
        var title = NoteTitleGenerator.Generate(new string('a', 58) + "😀😀😀");
        Assert.False(char.IsHighSurrogate(title[^2]), "no lone high surrogate before the ellipsis");
        Assert.Equal(new string('a', 58) + "…", title);
    }

    [Theory]
    [InlineData("Meeting notes,", "Meeting notes")]
    [InlineData("Meeting notes.", "Meeting notes")]
    [InlineData("Hello:", "Hello")]
    [InlineData("Hello;", "Hello")]
    [InlineData("What happened?", "What happened")]
    [InlineData("Really?!", "Really")]
    [InlineData("Wait…", "Wait")]
    [InlineData("word ,", "word")]
    [InlineData("שלום עולם.", "שלום עולם")]
    [InlineData("שלום־", "שלום")]
    public void Generate_RemovesOrdinaryTrailingPunctuation(
        string content,
        string expected) =>
        Assert.Equal(expected, NoteTitleGenerator.Generate(content));

    [Theory]
    [InlineData("Test: example")]
    [InlineData("hello-world test")]
    [InlineData("וכו׳")]
    [InlineData("צה״ל")]
    [InlineData("Hello 😀")]
    [InlineData("Price 5$")]
    [InlineData("Learn C#")]
    [InlineData("Discount 50%")]
    [InlineData("email@")]
    [InlineData("R&D")]
    [InlineData("value*")]
    [InlineData("path/")]
    [InlineData("Test (example)")]
    public void Generate_PreservesInternalAndMeaningfulTrailingCharacters(string content) =>
        Assert.Equal(content, NoteTitleGenerator.Generate(content));

    [Fact]
    public void Generate_PunctuationOnlyContentReturnsUntitledNote() =>
        Assert.Equal(NoteTitleGenerator.UntitledTitle, NoteTitleGenerator.Generate("?! …"));

    [Fact]
    public void Generate_RemovesPunctuationExposedByMaximumLengthTruncation()
    {
        var content = new string('a', NoteTitleGenerator.MaximumTitleLength - 2) + ", tail of the line";

        Assert.Equal(
            new string('a', NoteTitleGenerator.MaximumTitleLength - 2) + "…",
            NoteTitleGenerator.Generate(content));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("-- ..")]
    public void FromLine_NothingMeaningful_IsNull(string? line) =>
        Assert.Null(NoteTitleGenerator.FromLine(line));
}
