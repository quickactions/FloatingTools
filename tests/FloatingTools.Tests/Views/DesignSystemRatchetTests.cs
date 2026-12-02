using System.Text.RegularExpressions;

namespace FloatingTools.Tests.Views;

public sealed class DesignSystemRatchetTests
{
    // These ceilings record pre-migration debt. Future stages may lower them, but must
    // not add new local styling. The alpha-1 toolbar native hit target and
    // capture overlay colors remain in the counted view debt. Print/export
    // rendering is outside feature views because its output is theme-independent.
    private const int FeatureHexColorCeiling = 18;
    private const int FeatureCornerRadiusCeiling = 12;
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
        var namedLiteralCount = featureCode.Sum(path => Regex.Matches(File.ReadAllText(path),
            @"const\s+double\s+\w*Radius\s*=\s*[1-9]\d*(?:\.\d+)?\s*;").Count);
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

    // Controls that fall back to the default WPF look. Text-box template parts
    // (PART_ContentHost) are not scroll surfaces of their own and are not counted. Recorded
    // debt: Notes' two sideways-scrolling formula boxes (the shared style draws a vertical bar
    // only) and Calendar's "Show holidays" check box.
    private const int UnstyledScrollViewerCeiling = 2;
    private const int UnstyledCheckBoxCeiling = 1;

    [Fact]
    public void ScrollViewers_UseTheSharedStyle_NoNewDefaultScrollBars()
    {
        var unstyled = AppXaml().SelectMany(path => OpeningTags(path, "ScrollViewer"))
            .Where(tag => !tag.Contains("Style=", StringComparison.Ordinal)
                && !tag.Contains("PART_ContentHost", StringComparison.Ordinal))
            .ToList();
        Assert.True(unstyled.Count <= UnstyledScrollViewerCeiling,
            $"ScrollViewers without a style: {unstyled.Count}; ceiling: {UnstyledScrollViewerCeiling}{Environment.NewLine}{string.Join(Environment.NewLine, unstyled)}");

        // One built in code takes the shared style in the same file.
        var source = Path.Combine(RepositoryRoot(), "src", "FloatingTools.App");
        var codeBuilt = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => Regex.IsMatch(File.ReadAllText(path), @"new\s+ScrollViewer\b"))
            .Where(path => !File.ReadAllText(path).Contains("FloatingToolsSharedScrollViewerStyle", StringComparison.Ordinal))
            .ToList();
        Assert.True(codeBuilt.Count == 0, "ScrollViewers built in code without the shared style: " + string.Join(", ", codeBuilt));
    }

    [Fact]
    public void CheckBoxes_UseASharedStyle_NoNewDefaultCheckBoxes()
    {
        var unstyled = AppXaml().SelectMany(path => OpeningTags(path, "CheckBox"))
            .Where(tag => !tag.Contains("Style=", StringComparison.Ordinal))
            .ToList();
        Assert.True(unstyled.Count <= UnstyledCheckBoxCeiling,
            $"CheckBoxes without a style: {unstyled.Count}; ceiling: {UnstyledCheckBoxCeiling}{Environment.NewLine}{string.Join(Environment.NewLine, unstyled)}");
    }

    private static IEnumerable<string> AppXaml() => Directory.GetFiles(
        Path.Combine(RepositoryRoot(), "src", "FloatingTools.App"), "*.xaml", SearchOption.AllDirectories)
        .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    // Opening tags of an element (not property elements such as <ComboBox.ItemTemplate>).
    private static IEnumerable<string> OpeningTags(string path, string element) =>
        Regex.Matches(File.ReadAllText(path), $@"<{element}(?=[\s/>])[^>]*>", RegexOptions.Singleline)
            .Select(match => $"{Path.GetFileName(path)}: {Regex.Replace(match.Value, @"\s+", " ")}");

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
