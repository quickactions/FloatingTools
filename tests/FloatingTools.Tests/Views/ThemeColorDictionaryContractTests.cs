using System.Windows;
using System.Windows.Media;
using FloatingTools.Tests;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class ThemeColorDictionaryContractTests
{
    [Fact]
    public void DarkAndLightDictionaries_ExposeExactlyTheSameKeySet()
        => WpfTestApplication.Run(() =>
        {
            var dark = LoadDictionary("Colors.Dark.xaml");
            var light = LoadDictionary("Colors.Light.xaml");

            var darkKeys = dark.Keys.Cast<object>().Select(key => key.ToString()).ToHashSet();
            var lightKeys = light.Keys.Cast<object>().Select(key => key.ToString()).ToHashSet();

            Assert.Equal(darkKeys, lightKeys);
        });

    [Fact]
    public void ColorDictionaries_ContainNoParallelDarkOrLightPrefixedKeys()
        => WpfTestApplication.Run(() =>
        {
            var dark = LoadDictionary("Colors.Dark.xaml");

            Assert.All(dark.Keys.Cast<object>(), key =>
            {
                var name = key.ToString();
                Assert.DoesNotContain("Dark", name, StringComparison.Ordinal);
                Assert.DoesNotContain("Light", name, StringComparison.Ordinal);
            });
        });

    [Fact]
    public void ColorDictionaries_ExposeTheExpectedSemanticKeys()
        => WpfTestApplication.Run(() =>
        {
            var dark = LoadDictionary("Colors.Dark.xaml");

            // 35 Color entries + 35 matching SolidColorBrush entries (one per
            // color) + 2 opacity constants. C2 added 6 new semantic pairs
            // (SurfaceHeader, SurfaceSelected, StatusError, BorderDivider,
            // OverlayHover, OverlayPressed) on top of C1's original 18; C3
            // added 7 more (SurfaceMessageUser, AccentToday, AccentHoliday,
            // AccentFavorite, StatusWarning, Scrim, SurfaceInsertionHighlight);
            // StatusSuccess was added for the Settings connection-test verdict,
            // which needed a positive counterpart to StatusError. The tool strip
            // adds theme-aware solid secondary and selected-tile pairs. The Top-Dock
            // search surface and toolbar hover add two theme-aware pairs.
            Assert.Equal(74, dark.Count);
            Assert.True(dark.Contains("FloatingToolsColorStatusSuccess"));
            Assert.True(dark.Contains("FloatingToolsBrushStatusSuccess"));
            Assert.True(dark.Contains("FloatingToolsColorSurfaceBase"));
            Assert.True(dark.Contains("FloatingToolsBrushForegroundPrimary"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceHover"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfacePressed"));
            Assert.True(dark.Contains("FloatingToolsBrushBorderDefault"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceHeader"));
            Assert.True(dark.Contains("FloatingToolsColorTopDockSearchSurface"));
            Assert.True(dark.Contains("FloatingToolsBrushTopDockSearchSurface"));
            Assert.True(dark.Contains("FloatingToolsColorToolbarHover"));
            Assert.True(dark.Contains("FloatingToolsBrushToolbarHover"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceSelected"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceMessageUser"));
            Assert.True(dark.Contains("FloatingToolsBrushAccentToday"));
            Assert.True(dark.Contains("FloatingToolsBrushAccentHoliday"));
            Assert.True(dark.Contains("FloatingToolsBrushAccentFavorite"));
            Assert.True(dark.Contains("FloatingToolsBrushStatusWarning"));
            Assert.True(dark.Contains("FloatingToolsBrushScrim"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceInsertionHighlight"));
            Assert.True(dark.Contains("FloatingToolsBrushStatusError"));
            Assert.True(dark.Contains("FloatingToolsBrushBorderDivider"));
            Assert.True(dark.Contains("FloatingToolsBrushOverlayHover"));
            Assert.True(dark.Contains("FloatingToolsBrushOverlayPressed"));
            Assert.True(dark.Contains("FloatingToolsBrushToolPanelSecondary"));
            Assert.True(dark.Contains("FloatingToolsBrushToolPanelSelected"));
            Assert.True(dark.Contains("FloatingToolsOpacityDisabled"));
            Assert.True(dark.Contains("FloatingToolsOpacitySelection"));
        });

    [Fact]
    public void ToolbarHoverAndDotsHaveContrastInBothThemes()
        => WpfTestApplication.Run(() =>
        {
            foreach (var file in new[] { "Colors.Dark.xaml", "Colors.Light.xaml" })
            {
                var theme = LoadDictionary(file);
                var hover = ((SolidColorBrush)theme["FloatingToolsBrushToolbarHover"]).Color;
                var idle = ((SolidColorBrush)theme["FloatingToolsBrushSurfaceElevated"]).Color;
                var secondary = ((SolidColorBrush)theme["FloatingToolsBrushToolPanelSecondary"]).Color;
                var selected = ((SolidColorBrush)theme["FloatingToolsBrushToolPanelSelected"]).Color;
                var dots = ((SolidColorBrush)theme["FloatingToolsBrushForegroundPrimary"]).Color;
                static int Brightness(System.Windows.Media.Color color) => color.R + color.G + color.B;

                Assert.Equal((byte)255, hover.A);
                Assert.True(Math.Abs(Brightness(hover) - Brightness(idle)) >= 45, file);
                Assert.True(Math.Abs(Brightness(hover) - Brightness(secondary)) >= 45, file);
                Assert.True(Math.Abs(Brightness(hover) - Brightness(selected)) >= 25, file);
                Assert.True(Math.Abs(Brightness(dots) - Brightness(idle)) >= 350, file);
                Assert.True(Math.Abs(Brightness(dots) - Brightness(hover)) >= 350, file);
            }
        });

    [Fact]
    public void OpacityConstants_AreIdenticalAcrossBothDictionaries()
        => WpfTestApplication.Run(() =>
        {
            var dark = LoadDictionary("Colors.Dark.xaml");
            var light = LoadDictionary("Colors.Light.xaml");

            Assert.Equal(
                dark["FloatingToolsOpacityDisabled"],
                light["FloatingToolsOpacityDisabled"]);
            Assert.Equal(
                dark["FloatingToolsOpacitySelection"],
                light["FloatingToolsOpacitySelection"]);
        });

    private static ResourceDictionary LoadDictionary(string fileName) =>
        new()
        {
            Source = new Uri(
                $"pack://application:,,,/FloatingTools.App;component/SharedUi/Tokens/{fileName}",
                UriKind.Absolute)
        };
}
