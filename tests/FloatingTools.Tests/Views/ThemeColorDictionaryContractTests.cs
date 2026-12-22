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

            // 38 Color entries + 38 matching SolidColorBrush entries (one per
            // color) + 2 opacity constants. C2 added 6 new semantic pairs
            // (SurfaceHeader, SurfaceSelected, StatusError, BorderDivider,
            // OverlayHover, OverlayPressed) on top of C1's original 18; C3
            // added 7 more (SurfaceMessageUser, AccentToday, AccentHoliday,
            // AccentFavorite, StatusWarning, Scrim, SurfaceInsertionHighlight);
            // StatusSuccess was added for the Settings connection-test verdict,
            // which needed a positive counterpart to StatusError. The tool strip
            // adds theme-aware solid secondary and selected-tile pairs. The Top-Dock
            // search surface and toolbar hover add two theme-aware pairs;
            // Design System v1 adds BorderFocus and Accent. The readable Today
            // marker adds a foreground color/brush pair. SurfaceSearch is the one
            // shared Search surface; TopDockSearchSurface stays as its legacy alias.
            // FT-05 adds the tool hues and tints (5 x colour, tint, 2 brushes) and AccentHover,
            // AccentPressed and ForegroundOnAccent (colour and brush each).
            // FT-05 appearances add per-tool glyph and header-rule pairs (5 x 2 x 2), the selected-tile
            // outline pair, and the two non-colour traits (tool-mark visibility, header-rule thickness).
            Assert.Equal(132, dark.Count);
            Assert.True(dark.Contains("FloatingToolsColorStatusSuccess"));
            Assert.True(dark.Contains("FloatingToolsBrushStatusSuccess"));
            Assert.True(dark.Contains("FloatingToolsColorSurfaceBase"));
            Assert.True(dark.Contains("FloatingToolsBrushForegroundPrimary"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceHover"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfacePressed"));
            Assert.True(dark.Contains("FloatingToolsBrushBorderDefault"));
            Assert.True(dark.Contains("FloatingToolsBrushBorderFocus"));
            Assert.True(dark.Contains("FloatingToolsBrushAccent"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceHeader"));
            Assert.True(dark.Contains("FloatingToolsColorSurfaceSearch"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceSearch"));
            Assert.True(dark.Contains("FloatingToolsColorTopDockSearchSurface"));
            Assert.True(dark.Contains("FloatingToolsBrushTopDockSearchSurface"));
            Assert.True(dark.Contains("FloatingToolsColorToolbarHover"));
            Assert.True(dark.Contains("FloatingToolsBrushToolbarHover"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceSelected"));
            Assert.True(dark.Contains("FloatingToolsBrushSurfaceMessageUser"));
            Assert.True(dark.Contains("FloatingToolsBrushAccentToday"));
            Assert.True(dark.Contains("FloatingToolsBrushForegroundOnAccentToday"));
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

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void WpfHarness_LoadsEachThemeAndRestoresTheBaseline(string theme)
    {
        WpfTestApplication.RunInTheme(theme, () =>
        {
            var expected = LoadDictionary($"Colors.{theme}.xaml");
            foreach (var role in RequiredRoles)
                Assert.Equal(((SolidColorBrush)expected[$"FloatingToolsBrush{role}"]).Color,
                    ((SolidColorBrush)Application.Current.FindResource($"FloatingToolsBrush{role}")).Color);
        });
        WpfTestApplication.Run(() => Assert.Equal(
            ((SolidColorBrush)LoadDictionary("Colors.Dark.xaml")["FloatingToolsBrushSurfaceBase"]).Color,
            ((SolidColorBrush)Application.Current.FindResource("FloatingToolsBrushSurfaceBase")).Color));
    }

    private static readonly string[] RequiredRoles =
    [
        "SurfaceBase", "SurfaceElevated", "SurfaceControl", "SurfaceInput",
        "SurfaceHover", "SurfacePressed", "SurfaceSelected", "SurfaceHeader",
        "BorderDefault", "BorderInput", "BorderFocus", "ForegroundPrimary",
        "ForegroundSecondary", "ForegroundMuted", "Accent"
    ];

    [Theory]
    [InlineData("Colors.Light.xaml", "#FFF1F2F4", "#FFFBFBFC", "#FFE8EAED",
        "#FFDEE2E7", "#FFD5DAE0", "#FFCCD3DB", "#FF4455D6")]
    [InlineData("Colors.Dark.xaml", "#FF181A1D", "#FF202328", "#FF282C31",
        "#FF32373D", "#FF393F46", "#FF424950", "#FF8C9AFF")]
    public void SoftGraphiteRolesAndLegacyAliases_ResolveToApprovedValues(
        string file, string baseHex, string raisedHex, string controlHex,
        string hoverHex, string pressedHex, string selectedHex, string accentHex)
        => WpfTestApplication.Run(() =>
        {
            var theme = LoadDictionary(file);
            Color ColorOf(string role) => ((SolidColorBrush)theme[$"FloatingToolsBrush{role}"]).Color;
            Assert.Equal((Color)ColorConverter.ConvertFromString(baseHex), ColorOf("SurfaceBase"));
            Assert.Equal((Color)ColorConverter.ConvertFromString(raisedHex), ColorOf("SurfaceElevated"));
            foreach (var role in new[] { "SurfaceControl", "SurfaceInput", "SurfaceHeader", "ToolPanelSecondary" })
                Assert.Equal((Color)ColorConverter.ConvertFromString(controlHex), ColorOf(role));
            foreach (var role in new[] { "SurfaceHover", "SurfaceSubtleHover", "ToolbarHover", "OverlayHover" })
                Assert.Equal((Color)ColorConverter.ConvertFromString(hoverHex), ColorOf(role));
            Assert.Equal((Color)ColorConverter.ConvertFromString(pressedHex), ColorOf("SurfacePressed"));
            Assert.Equal(ColorOf("SurfacePressed"), ColorOf("OverlayPressed"));
            foreach (var role in new[] { "SurfaceSelected", "ToolPanelSelected" })
                Assert.Equal((Color)ColorConverter.ConvertFromString(selectedHex), ColorOf(role));
            Assert.Equal((Color)ColorConverter.ConvertFromString(accentHex), ColorOf("Accent"));
            Assert.Equal(ColorOf("Accent"), ColorOf("BorderFocus"));
            // FT-05: the app accent is indigo; the Calendar's Today marker keeps its own colour.
            Assert.NotEqual(ColorOf("Accent"), ColorOf("AccentToday"));
            Assert.Equal(ColorOf("BorderDefault"), ColorOf("BorderDivider"));
            foreach (var role in RequiredRoles)
            {
                Assert.True(theme.Contains($"FloatingToolsColor{role}"));
                Assert.True(theme.Contains($"FloatingToolsBrush{role}"));
            }
            Assert.NotSame(theme["FloatingToolsBrushSurfaceInput"], theme["FloatingToolsBrushSurfaceElevated"]);
        });

    [Theory]
    [InlineData("Colors.Light.xaml", false)]
    [InlineData("Colors.Dark.xaml", true)]
    public void SoftGraphiteContrastAndStateLadder_AreReadable(string file, bool dark)
        => WpfTestApplication.Run(() =>
        {
            var theme = LoadDictionary(file);
            Color C(string role) => ((SolidColorBrush)theme[$"FloatingToolsBrush{role}"]).Color;
            foreach (var surface in new[] { "SurfaceBase", "SurfaceElevated", "SurfaceControl", "SurfaceInput" })
            {
                Assert.True(Contrast(C("ForegroundPrimary"), C(surface)) >= 4.5, $"{file} primary/{surface}");
                Assert.True(Contrast(C("ForegroundSecondary"), C(surface)) >= 4.5, $"{file} secondary/{surface}");
                Assert.True(Contrast(C("ForegroundMuted"), C(surface)) >= 3.5, $"{file} muted/{surface}");
            }
            Assert.True(Contrast(C("BorderFocus"), C("BorderInput")) >= 1.5, file);
            var ladder = new[] { "SurfaceControl", "SurfaceHover", "SurfacePressed", "SurfaceSelected" }
                .Select(role => Luminance(C(role))).ToArray();
            Assert.True(dark
                ? ladder.Zip(ladder.Skip(1)).All(pair => pair.First < pair.Second)
                : ladder.Zip(ladder.Skip(1)).All(pair => pair.First > pair.Second), file);
        });

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255d;
            return normalized <= 0.04045 ? normalized / 12.92
                : Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var first = Luminance(a);
        var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    [Fact]
    public void FoundationRadiusAndTypographyTokens_ResolveWithoutChangingLegacyRadii()
        => WpfTestApplication.Run(() =>
        {
            var radii = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/FloatingTools.App;component/SharedUi/Tokens/Radii.xaml")
            };
            var typography = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/FloatingTools.App;component/SharedUi/Tokens/Typography.xaml")
            };
            Assert.Equal(new CornerRadius(5), radii["FloatingToolsRadiusControl"]);
            Assert.Equal(new CornerRadius(8), radii["FloatingToolsRadiusOuter"]);
            Assert.Equal(new CornerRadius(4), radii["FloatingToolsRadiusScrollThumb"]);
            Assert.Equal(15d, typography["FloatingToolsFontSizeTitle"]);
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
                Assert.Equal((byte)255, hover.A);
                Assert.True(Contrast(hover, idle) >= 1.08, file);
                Assert.True(Contrast(hover, secondary) >= 1.07, file);
                Assert.True(Contrast(hover, selected) >= 1.07, file);
                Assert.True(Contrast(dots, idle) >= 10, file);
                Assert.True(Contrast(dots, hover) >= 9, file);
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
