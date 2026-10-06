using FloatingTools.App.Controls;

namespace FloatingTools.Tests.Controls;

public sealed class ResponsiveImageSizeCalculatorTests
{
    [Fact]
    public void NarrowPanel_ClampsEffectiveWidthAndScalesHeight()
    {
        var result = ResponsiveImageSizeCalculator.Calculate(600, 332, 1.5);

        Assert.Equal(300, result.Width);
        Assert.Equal(200, result.Height);
    }

    [Fact]
    public void WiderPanel_RestoresRequestedSavedWidth()
    {
        var standard = ResponsiveImageSizeCalculator.Calculate(600, 332, 1.5);
        var large = ResponsiveImageSizeCalculator.Calculate(600, 700, 1.5);

        Assert.Equal(300, standard.Width);
        Assert.Equal(600, large.Width);
        Assert.Equal(400, large.Height);
    }

    [Fact]
    public void NewlyInsertedNaturalWidth_ReflowsBothWaysWithoutDistortingAspectRatio()
    {
        const double intendedWidth = 900;
        const double aspectRatio = 2;

        var standard = ResponsiveImageSizeCalculator.Calculate(intendedWidth, 300, aspectRatio);
        var large = ResponsiveImageSizeCalculator.Calculate(intendedWidth, 560, aspectRatio);
        var standardAgain = ResponsiveImageSizeCalculator.Calculate(intendedWidth, 300, aspectRatio);

        Assert.Equal((268d, 134d), (standard.Width, standard.Height));
        Assert.Equal((528d, 264d), (large.Width, large.Height));
        Assert.Equal(standard, standardAgain);
    }

    [Fact]
    public void SmallNaturalImage_DoesNotUpscaleInLargePanel()
    {
        var result = ResponsiveImageSizeCalculator.Calculate(180, 560, 1.5);

        Assert.Equal((180d, 120d), (result.Width, result.Height));
    }

    [Fact]
    public void ManuallyResizedOrLegacyWidth_RemainsTheIntendedMaximum()
    {
        var manualLarge = ResponsiveImageSizeCalculator.Calculate(320, 560, 2);
        var manualNarrow = ResponsiveImageSizeCalculator.Calculate(320, 282, 2);
        var legacyLarge = ResponsiveImageSizeCalculator.Calculate(268, 560, 2);

        Assert.Equal((320d, 160d), (manualLarge.Width, manualLarge.Height));
        Assert.Equal((250d, 125d), (manualNarrow.Width, manualNarrow.Height));
        Assert.Equal((268d, 134d), (legacyLarge.Width, legacyLarge.Height));
    }

    [Fact]
    public void InvalidInputs_ProduceFinitePositiveSize()
    {
        var result = ResponsiveImageSizeCalculator.Calculate(
            double.NaN,
            double.PositiveInfinity,
            0);

        Assert.True(double.IsFinite(result.Width));
        Assert.True(double.IsFinite(result.Height));
        Assert.True(result.Width > 0);
        Assert.True(result.Height > 0);
    }
}
