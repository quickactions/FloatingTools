using System.Text.RegularExpressions;

namespace FloatingTools.Tests.Views;

public sealed class DesignSystemRatchetTests
{
    // These ceilings record pre-migration debt. Future stages may lower them, but must
    // not add new local styling. The alpha-1 toolbar native hit target and
    // capture overlay colors remain in the counted view debt. Print/export
    // rendering is outside feature views because its output is theme-independent.
    private const int FeatureHexColorCeiling = 18;
    private const int FeatureCornerRadiusCeiling = 29;
    private const int FeatureStateTriggerCeiling = 37;

    [Fact]
    public void FeatureViews_DoNotIncreaseHardcodedHexColors()
    {
        var count = FeatureXaml().Sum(path => Regex.Matches(File.ReadAllText(path),
            @"#[0-9A-Fa-f]{6}(?:[0-9A-Fa-f]{2})?\b").Count);
        Assert.True(count <= FeatureHexColorCeiling,
            $"Hardcoded feature-view colors: {count}; ceiling: {FeatureHexColorCeiling}");
    }

    [Fact]
    public void FeatureViewsAndGeometry_DoNotIncreaseHardcodedRadii()
    {
        var xamlCount = FeatureXaml().Sum(path => Regex.Matches(File.ReadAllText(path),
            "CornerRadius=\"(?=[^\"]*[1-9])[^\"]+\"").Count);
        var source = Path.Combine(RepositoryRoot(), "src", "FloatingTools.App");
        var featureCode = new[] { "Views", "Services" }
            .SelectMany(directory => Directory.GetFiles(Path.Combine(source, directory), "*.cs",
                SearchOption.AllDirectories));
        var literalCount = featureCode.Sum(path => Regex.Matches(File.ReadAllText(path),
            @"new\s+CornerRadius\s*\([^)]*(?<![A-Za-z])(?:[1-9]\d*)(?:\.\d+)?(?![A-Za-z])[^)]*\)").Count);
        var namedLiteralCount = Regex.Matches(File.ReadAllText(Path.Combine(source,
                "Views", "PanelChromeCornerRadiusCalculator.cs")),
            @"const\s+double\s+Radius\s*=\s*[1-9]\d*(?:\.\d+)?\s*;").Count;
        var count = xamlCount + literalCount + namedLiteralCount;
        Assert.True(count <= FeatureCornerRadiusCeiling,
            $"Hardcoded feature radii: {count}; ceiling: {FeatureCornerRadiusCeiling}");
    }

    [Fact]
    public void FeatureViews_DoNotIncreaseLocalStateTriggers()
    {
        var count = FeatureXaml().Sum(path => Regex.Matches(File.ReadAllText(path),
            "<(?:Trigger|Condition)\\b[^>]*\\bProperty=\"(?:IsMouseOver|IsPressed|IsKeyboardFocused)\"",
            RegexOptions.Singleline).Count);
        Assert.True(count <= FeatureStateTriggerCeiling,
            $"Local feature state triggers: {count}; ceiling: {FeatureStateTriggerCeiling}");
    }

    private static string[] FeatureXaml() => Directory.GetFiles(
        Path.Combine(RepositoryRoot(), "src", "FloatingTools.App", "Views"), "*.xaml",
        SearchOption.AllDirectories);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "FloatingTools.App")))
                return directory.FullName;
        }
        throw new DirectoryNotFoundException("FloatingTools repository root was not found.");
    }
}
