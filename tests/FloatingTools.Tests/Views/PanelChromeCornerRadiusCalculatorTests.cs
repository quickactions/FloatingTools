using System.Text.RegularExpressions;
using System.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed class PanelChromeCornerRadiusCalculatorTests
{
    private const double R = 8;
    private static readonly ToolSize Side = new(300, 500);
    private static readonly ToolSize Top = new(460, 300);

    private static CornerRadius C(double tl, double tr, double br, double bl) => new(tl, tr, br, bl);

    [Fact]
    public void DockLeft_RoundsOnlyTheFreeRightSide()
    {
        var radii = PanelChromeCornerRadiusCalculator.Calculate(
            DockSide.Left, TopOpeningDirection.Right, R, Side);

        Assert.Equal(C(0, R, R, 0), radii.Panel);
        Assert.Equal(C(0, R, 0, 0), radii.Header);
        Assert.Equal(C(0, 0, R, 0), radii.ActiveContent);
    }

    [Fact]
    public void DockRight_RoundsOnlyTheFreeLeftSide()
    {
        var radii = PanelChromeCornerRadiusCalculator.Calculate(
            DockSide.Right, TopOpeningDirection.Right, R, Side);

        Assert.Equal(C(R, 0, 0, R), radii.Panel);
        Assert.Equal(C(R, 0, 0, 0), radii.Header);
        Assert.Equal(C(0, 0, 0, R), radii.ActiveContent);
    }

    [Theory]
    [InlineData(TopOpeningDirection.Right)]
    [InlineData(TopOpeningDirection.Left)]
    public void DockTop_SquaresBothTopCornersBecauseTheyTouchTheScreenEdge(TopOpeningDirection opening)
    {
        var radii = PanelChromeCornerRadiusCalculator.Calculate(DockSide.Top, opening, R, Top);

        Assert.Equal(C(0, 0, R, R), radii.Panel);
        Assert.Equal(C(0, 0, 0, 0), radii.Header);
        Assert.Equal(C(0, 0, R, R), radii.ActiveContent);
    }

    [Fact]
    public void ShortTopPanel_SquaresItsBottomCornerOnTheToolbarSide()
    {
        var right = PanelChromeCornerRadiusCalculator.Calculate(
            DockSide.Top, TopOpeningDirection.Right, R, new ToolSize(460, 60));
        var left = PanelChromeCornerRadiusCalculator.Calculate(
            DockSide.Top, TopOpeningDirection.Left, R, new ToolSize(460, 60));

        Assert.Equal(C(0, 0, R, 0), right.Panel);
        Assert.Equal(C(0, 0, 0, R), left.Panel);
    }

    [Theory]
    [InlineData(DockSide.Left)]
    [InlineData(DockSide.Right)]
    public void SidePanelBelowTheToolbar_KeepsItsTopEdgeFlushAgainstThemSoNoWedgeShowsAtTheJoin(DockSide dock)
    {
        var radii = PanelChromeCornerRadiusCalculator.Calculate(dock, TopOpeningDirection.Right, R, Side);

        var screenSideTop = dock == DockSide.Left ? radii.Panel.TopLeft : radii.Panel.TopRight;
        Assert.Equal(0, screenSideTop);
    }

    [Fact]
    public void RadiusIsAnInput()
    {
        var radii = PanelChromeCornerRadiusCalculator.Calculate(
            DockSide.Left, TopOpeningDirection.Right, 5, Side);

        Assert.Equal(C(0, 5, 5, 0), radii.Panel);
    }

    [Fact]
    public void ProductionChrome_ReadsTheOuterRadiusFromTheDesignToken_NotALiteral()
    {
        var root = RepositoryRoot();
        var app = Path.Combine(root, "src", "FloatingTools.App");
        var calculator = File.ReadAllText(Path.Combine(app, "Views", "PanelChromeCornerRadiusCalculator.cs"));
        var panel = File.ReadAllText(Path.Combine(app, "Views", "PanelWindow.xaml.cs"));
        var toolbar = File.ReadAllText(Path.Combine(app, "Views", "ToolbarWindow.xaml.cs"));
        var radii = File.ReadAllText(Path.Combine(app, "SharedUi", "Tokens", "Radii.xaml"));

        Assert.Contains("x:Key=\"FloatingToolsRadiusOuter\">8<", radii);
        Assert.Contains("DesignRadius.Outer(this)", panel);
        Assert.Contains("DesignRadius.Outer(this)", toolbar);
        foreach (var file in new[]
        {
            "Views/PanelChromeCornerRadiusCalculator.cs", "Services/ToolStripLayoutCalculator.cs",
            "Services/ToolStripCornerCalculator.cs", "Services/ConnectedCornerResolver.cs",
            "Services/DockChromeFrame.cs"
        })
        {
            var code = File.ReadAllText(Path.Combine([app, .. file.Split('/')]));
            Assert.DoesNotMatch(new Regex(@"CornerRadius\s*\([^)]*[1-9]"), code);
            Assert.DoesNotMatch(new Regex(@"\bRadius\s*=\s*\d"), code);
        }

        Assert.DoesNotContain("12", calculator.Replace("100_000", string.Empty));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("FloatingTools.sln");
    }
}
