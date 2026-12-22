using System.Text.RegularExpressions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// FT-05 Direction A: the tool hues, the shared accent and the muted text are tokens, so their
/// legibility is checked on the token files themselves, in both themes.
/// </summary>
public sealed class IdentityTokenTests
{
    private static readonly string[] Tools = ["Controller", "Translation", "Notes", "QuickChat", "Calendar"];

    public static TheoryData<string> Themes => new() { "Dark", "Light" };

    [Theory]
    [MemberData(nameof(Themes))]
    public void BothThemesDefineTheSameKeys(string theme)
    {
        var dark = Keys("Dark");
        var light = Keys("Light");
        Assert.Empty(dark.Except(light));
        Assert.Empty(light.Except(dark));
        foreach (var tool in Tools)
        {
            Assert.Contains($"FloatingToolsColorTool{tool}", Keys(theme));
            Assert.Contains($"FloatingToolsColorTool{tool}Tint", Keys(theme));
            Assert.Contains($"FloatingToolsBrushTool{tool}", Keys(theme));
            Assert.Contains($"FloatingToolsBrushTool{tool}Tint", Keys(theme));
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void ToolHuesAreLegibleOnEverySurfaceTheyAreDrawnOn(string theme)
    {
        var c = Colors(theme);
        foreach (var tool in Tools)
        {
            var hue = c[$"FloatingToolsColorTool{tool}"];
            // A glyph is a graphic: 3:1. It sits on the tile, the panel, a hovered tile, and its own selected tint.
            foreach (var surface in new[] { "SurfaceControl", "SurfaceElevated", "SurfaceBase", "SurfaceHover" })
                Assert.True(Contrast(hue, c[$"FloatingToolsColor{surface}"]) >= 3.0,
                    $"{theme} {tool} on {surface}: {Contrast(hue, c[$"FloatingToolsColor{surface}"]):F2}");
            var tint = c[$"FloatingToolsColorTool{tool}Tint"];
            Assert.True(Contrast(hue, tint) >= 3.0, $"{theme} {tool} on its tint: {Contrast(hue, tint):F2}");
        }
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void ToolHuesStayDistinctFromEachOtherAndFromTheAccent(string theme)
    {
        var c = Colors(theme);
        var all = Tools.Select(t => (Name: t, Color: c[$"FloatingToolsColorTool{t}"]))
            .Append((Name: "Accent", Color: c["FloatingToolsColorAccent"])).ToList();
        for (var i = 0; i < all.Count; i++)
            for (var j = i + 1; j < all.Count; j++)
                Assert.True(Distance(all[i].Color, all[j].Color) >= 20,
                    $"{theme}: {all[i].Name} vs {all[j].Name} ΔE {Distance(all[i].Color, all[j].Color):F1}");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void TextAndAccentFillMeetReadableContrast(string theme)
    {
        var c = Colors(theme);
        foreach (var text in new[] { "ForegroundPrimary", "ForegroundSecondary", "ForegroundMuted" })
            foreach (var surface in new[] { "SurfaceBase", "SurfaceElevated", "SurfaceControl" })
                Assert.True(Contrast(c[$"FloatingToolsColor{text}"], c[$"FloatingToolsColor{surface}"]) >= 4.5,
                    $"{theme} {text} on {surface}: {Contrast(c[$"FloatingToolsColor{text}"], c[$"FloatingToolsColor{surface}"]):F2}");
        foreach (var fill in new[] { "Accent", "AccentHover", "AccentPressed" })
            Assert.True(Contrast(c["FloatingToolsColorForegroundOnAccent"], c[$"FloatingToolsColor{fill}"]) >= 4.5,
                $"{theme} glyph on {fill}");
        // The accent is also drawn as a ring and a mark on the panel itself.
        Assert.True(Contrast(c["FloatingToolsColorBorderFocus"], c["FloatingToolsColorSurfaceBase"]) >= 3.0);
        Assert.True(Contrast(c["FloatingToolsColorBorderFocus"], c["FloatingToolsColorSurfaceControl"]) >= 3.0);
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void CalendarKeepsItsOwnSemanticColours(string theme)
    {
        var c = Colors(theme);
        // Today is not the app accent, so the Calendar's meaning survives the new accent.
        Assert.NotEqual(c["FloatingToolsColorAccent"], c["FloatingToolsColorAccentToday"]);
        Assert.True(Distance(c["FloatingToolsColorAccent"], c["FloatingToolsColorAccentToday"]) >= 15);
    }

    private static HashSet<string> Keys(string theme) =>
        Regex.Matches(File.ReadAllText(Path(theme)), "x:Key=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();

    private static Dictionary<string, (double R, double G, double B)> Colors(string theme) =>
        Regex.Matches(File.ReadAllText(Path(theme)), "<Color x:Key=\"([^\"]+)\">#([0-9A-Fa-f]{8})</Color>")
            .ToDictionary(m => m.Groups[1].Value, m =>
            {
                var hex = m.Groups[2].Value;
                return (Convert.ToInt32(hex[2..4], 16) / 255.0, Convert.ToInt32(hex[4..6], 16) / 255.0,
                    Convert.ToInt32(hex[6..8], 16) / 255.0);
            });

    private static string Path(string theme)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "FloatingTools.App")))
            directory = directory.Parent;
        return System.IO.Path.Combine(directory!.FullName, "src", "FloatingTools.App", "SharedUi", "Tokens", $"Colors.{theme}.xaml");
    }

    private static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static double Luminance((double R, double G, double B) c) =>
        0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

    private static double Contrast((double R, double G, double B) a, (double R, double G, double B) b)
    {
        var x = Luminance(a);
        var y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static (double L, double A, double B) Lab((double R, double G, double B) c)
    {
        var r = Linear(c.R);
        var g = Linear(c.G);
        var b = Linear(c.B);
        var x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047;
        var y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        var z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16.0 / 116;
        return (116 * F(y) - 16, 500 * (F(x) - F(y)), 200 * (F(y) - F(z)));
    }

    private static double Distance((double R, double G, double B) a, (double R, double G, double B) b)
    {
        var p = Lab(a);
        var q = Lab(b);
        return Math.Sqrt(Math.Pow(p.L - q.L, 2) + Math.Pow(p.A - q.A, 2) + Math.Pow(p.B - q.B, 2));
    }
}
