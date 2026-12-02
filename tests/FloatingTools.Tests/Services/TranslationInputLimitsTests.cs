using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class TranslationInputLimitsTests
{
    [Fact]
    public void CountWords_OneEnglishWord_ReturnsOne()
    {
        Assert.Equal(1, TranslationInputLimits.CountWords("hello"));
    }

    [Fact]
    public void CountWords_ExactlyTheMaximumWords_IsWithinLimit()
    {
        var text = string.Join(' ', Enumerable.Repeat("word", TranslationInputLimits.MaximumWordCount));

        Assert.Equal(400, TranslationInputLimits.CountWords(text));
        Assert.True(TranslationInputLimits.IsWithinWordLimit(text));
    }

    [Fact]
    public void CountWords_OneWordOverTheMaximum_ExceedsLimit()
    {
        var text = string.Join(' ', Enumerable.Repeat("word", TranslationInputLimits.MaximumWordCount + 1));

        Assert.Equal(401, TranslationInputLimits.CountWords(text));
        Assert.False(TranslationInputLimits.IsWithinWordLimit(text));
    }

    [Fact]
    public void TextOverTheCharacterLimit_ExceedsLimit_EvenWithFewWords()
    {
        Assert.True(TranslationInputLimits.IsWithinWordLimit(new string('a', TranslationInputLimits.MaximumLength)));
        Assert.False(TranslationInputLimits.IsWithinWordLimit(new string('a', TranslationInputLimits.MaximumLength + 1)));
    }

    [Fact]
    public void TypedText_SharesTheCapturedTextLimit()
    {
        // Translation scales its output budget with the text, so typed text has no smaller limit.
        Assert.Equal(FloatingTools.App.Services.Operations.TranslationOperations.CapturedTextMaximumWordCount, TranslationInputLimits.MaximumWordCount);
        Assert.Equal(FloatingTools.App.Services.Operations.TranslationOperations.CapturedTextMaximumLength, TranslationInputLimits.MaximumLength);
    }

    [Fact]
    public void CountWords_MultipleWhitespaceCharacters_DoNotCreateWords()
    {
        Assert.Equal(
            3,
            TranslationInputLimits.CountWords("one    two\t\tthree"));
    }

    [Fact]
    public void CountWords_MultipleLines_CountsOneCombinedRequest()
    {
        Assert.Equal(
            4,
            TranslationInputLimits.CountWords("one two\r\nthree\n\nfour"));
    }

    [Fact]
    public void CountWords_HebrewText_UsesSameWhitespaceRule()
    {
        Assert.Equal(3, TranslationInputLimits.CountWords("שלום   עולם יפה"));
    }

    [Fact]
    public void CountWords_EnglishText_UsesSameWhitespaceRule()
    {
        Assert.Equal(3, TranslationInputLimits.CountWords("translate this sentence"));
    }
}
