using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

public sealed class OcrTextValidatorTests
{
    [Theory]
    [InlineData("*")]
    [InlineData("|")]
    [InlineData("7")]
    [InlineData("* | 7")]
    [InlineData("z")]
    [InlineData("  \r\n  ")]
    public void ContainsMeaningfulText_NoiseOnlyResultIsRejected(string text)
    {
        Assert.False(OcrTextValidator.ContainsMeaningfulText(text));
    }

    [Theory]
    [InlineData("HELLO")]
    [InlineData("NO!")]
    [InlineData("I")]
    [InlineData("A")]
    [InlineData("Chapter 7")]
    [InlineData("HEADMISTRESS * PEARL")]
    [InlineData("I DON'T KNOW WHAT HE WANTS. z")]
    public void ContainsMeaningfulText_RealTextIsAcceptedIntact(string text)
    {
        Assert.True(OcrTextValidator.ContainsMeaningfulText(text));
    }

    [Fact]
    public void Validation_DoesNotModifyAcceptedText()
    {
        const string text = "HEADMISTRESS * PEARL, I'VE TRIED MY BEST...";

        var accepted = OcrTextValidator.ContainsMeaningfulText(text);

        Assert.True(accepted);
        Assert.Equal("HEADMISTRESS * PEARL, I'VE TRIED MY BEST...", text);
    }
}
