using System.Text.RegularExpressions;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Views;

/// <summary>
/// FT-05 appearance styles: every look is a full colour dictionary with the same keys as the base
/// (Graphite Tint) one, so each works in both themes. These read the token files, so the legibility
/// rules hold for every look without opening a window.
/// </summary>
public sealed class AppearanceStyleTokenTests
{
    private static readonly string[] Tools = ["Controller", "Translation", "Notes", "QuickChat", "Calendar"];

    // Warnings, errors, success and the Calendar day states keep their meaning in every look.
    private static readonly string[] SemanticColors =
    [
        "StatusError", "StatusSuccess", "StatusWarning", "AccentToday", "AccentHoliday", "AccentFavorite",
        "ForegroundOnAccentToday"
    ];

    public static TheoryData<string, string> Looks
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var style in new[] { "Slate", "Paper", "Ink", "Mono" })
                foreach (var theme in new[] { "Dark", "Light" })
                    data.Add(style, theme);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void EveryLookDefinesExactlyTheKeysOfTheBaseDictionary(string style, string theme)
    {
        var baseKeys = Keys(Read($"Colors.{theme}.xaml"));
        var lookKeys = Keys(Read($"Appearances/{style}.{theme}.xaml"));
        Assert.Empty(baseKeys.Except(lookKeys));
        Assert.Empty(lookKeys.Except(baseKeys));
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void SemanticColoursKeepTheirBaseValues(string style, string theme)
    {
        var baseColors = Colors(Read($"Colors.{theme}.xaml"));
        var look = Colors(Read($"Appearances/{style}.{theme}.xaml"));
        foreach (var name in SemanticColors)
            Assert.Equal(baseColors[$"FloatingToolsColor{name}"], look[$"FloatingToolsColor{name}"]);
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void TextAccentAndGlyphsAreLegibleInEveryLook(string style, string theme)
    {
        var c = Colors(Read($"Appearances/{style}.{theme}.xaml"));
        foreach (var surface in new[] { "SurfaceBase", "SurfaceElevated", "SurfaceControl" })
        {
            var back = c[$"FloatingToolsColor{surface}"];
            foreach (var text in new[] { "ForegroundPrimary", "ForegroundSecondary", "ForegroundMuted" })
                Assert.True(Contrast(c[$"FloatingToolsColor{text}"], back) >= 4.5,
                    $"{style} {theme} {text} on {surface}: {Contrast(c[$"FloatingToolsColor{text}"], back):F2}");
            Assert.True(Contrast(c["FloatingToolsColorAccent"], back) >= 3.0,
                $"{style} {theme} accent on {surface}");
            Assert.True(Contrast(c["FloatingToolsColorBorderFocus"], back) >= 3.0,
                $"{style} {theme} focus border on {surface}");
        }

        Assert.True(Contrast(c["FloatingToolsColorForegroundOnAccent"], c["FloatingToolsColorAccent"]) >= 4.5,
            $"{style} {theme} text on the accent fill");
        foreach (var tool in Tools)
        {
            var glyph = c[$"FloatingToolsColorToolGlyph{tool}"];
            Assert.True(Contrast(glyph, c["FloatingToolsColorSurfaceControl"]) >= 3.0, $"{style} {theme} {tool} glyph on the tile");
            Assert.True(Contrast(glyph, c[$"FloatingToolsColorTool{tool}Tint"]) >= 3.0, $"{style} {theme} {tool} glyph on its selected tint");
        }
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void MonoHasNoChromaticAccentOrToolColour(string theme)
    {
        var colors = Colors(Read($"Appearances/Mono.{theme}.xaml"));
        var chromatic = colors
            .Where(pair => !SemanticColors.Any(name => pair.Key == $"FloatingToolsColor{name}"))
            .Where(pair => Math.Abs(pair.Value.R - pair.Value.G) > 0.004 || Math.Abs(pair.Value.G - pair.Value.B) > 0.004)
            .Select(pair => pair.Key)
            .ToList();
        // Only the semantic colours (and the focus/status ones derived from them) may carry hue.
        Assert.DoesNotContain("FloatingToolsColorAccent", chromatic);
        Assert.DoesNotContain("FloatingToolsColorAccentHover", chromatic);
        Assert.DoesNotContain("FloatingToolsColorAccentPressed", chromatic);
        Assert.DoesNotContain("FloatingToolsColorBorderFocus", chromatic);
        Assert.DoesNotContain("FloatingToolsColorSurfaceSelected", chromatic);
        foreach (var tool in Tools)
        {
            Assert.DoesNotContain($"FloatingToolsColorTool{tool}", chromatic);
            Assert.DoesNotContain($"FloatingToolsColorTool{tool}Tint", chromatic);
            Assert.DoesNotContain($"FloatingToolsColorToolGlyph{tool}", chromatic);
        }
    }

    [Theory]
    [MemberData(nameof(Looks))]
    public void OnlyGraphiteTintKeepsTheDecorativeToolDot(string style, string theme)
    {
        Assert.Contains("<Visibility x:Key=\"FloatingToolsToolMarkVisibility\">Collapsed</Visibility>",
            Read($"Appearances/{style}.{theme}.xaml"));
        Assert.Contains("<Visibility x:Key=\"FloatingToolsToolMarkVisibility\">Visible</Visibility>",
            Read($"Colors.{theme}.xaml"));
    }

    [Theory]
    [InlineData("Slate", "Dark", "Appearances/Slate.Dark.xaml")]
    [InlineData("Paper", "Light", "Appearances/Paper.Light.xaml")]
    [InlineData("Ink", "Dark", "Appearances/Ink.Dark.xaml")]
    [InlineData("Mono", "Light", "Appearances/Mono.Light.xaml")]
    [InlineData("GraphiteTint", "Dark", "Colors.Dark.xaml")]
    [InlineData("GraphiteTint", "Light", "Colors.Light.xaml")]
    public void DictionaryForPicksTheStyleAndThemeFile(string style, string theme, string expected)
        // The pack:// scheme is registered once WPF's application object exists.
        => WpfTestApplication.Run(() =>
        {
            var uri = ThemeService.DictionaryFor(Enum.Parse<AppAppearanceStyle>(style), Enum.Parse<AppTheme>(theme));
            Assert.EndsWith("SharedUi/Tokens/" + expected, uri.ToString());
            Assert.True(File.Exists(Path.Combine(TokenDirectory(), expected.Replace('/', Path.DirectorySeparatorChar))));
        });

    private static string TokenDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "FloatingTools.App")))
            directory = directory.Parent;
        return Path.Combine(directory!.FullName, "src", "FloatingTools.App", "SharedUi", "Tokens");
    }

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(TokenDirectory(), relative.Replace('/', Path.DirectorySeparatorChar)));

    private static HashSet<string> Keys(string xaml) =>
        Regex.Matches(xaml, "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();

    private static Dictionary<string, (double R, double G, double B)> Colors(string xaml) =>
        Regex.Matches(xaml, "<Color x:Key=\"([^\"]+)\">#([0-9A-Fa-f]{8})</Color>")
            .ToDictionary(m => m.Groups[1].Value, m =>
            {
                var hex = m.Groups[2].Value;
                return (Convert.ToInt32(hex[2..4], 16) / 255.0, Convert.ToInt32(hex[4..6], 16) / 255.0,
                    Convert.ToInt32(hex[6..8], 16) / 255.0);
            });

    private static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static double Luminance((double R, double G, double B) c) =>
        0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

    private static double Contrast((double R, double G, double B) a, (double R, double G, double B) b)
    {
        var x = Luminance(a);
        var y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
