using System.Xml.Linq;
using FloatingTools.App.Models;

namespace FloatingTools.Tests.Views;

public sealed class WindowChromeSharedStyleContractTests
{
    private static readonly XNamespace Presentation =
        "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly XNamespace X =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void ToolbarChrome_UsesSharedBasesAndPreservesItsSpecializedInteractions()
    {
        var document = LoadView("ToolbarWindow.xaml");
        var contextMenuStyle = FindImplicitStyle(
            document, "{x:Type ContextMenu}");
        var menuItemStyle = FindImplicitStyle(document, "{x:Type MenuItem}");
        var toolbarButtonStyle = FindStyle(document, "ToolbarButtonStyle");
        var overflowButtonStyle = FindStyle(document, "OverflowButtonStyle");

        Assert.Equal(
            "{StaticResource FloatingToolsSharedContextMenuStyle}",
            (string?)contextMenuStyle.Attribute("BasedOn"));
        Assert.NotEmpty(contextMenuStyle.Descendants(Presentation + "DropShadowEffect"));
        Assert.Equal(
            "{StaticResource FloatingToolsSharedMenuItemStyle}",
            (string?)menuItemStyle.Attribute("BasedOn"));
        Assert.Contains(
            "{DynamicResource FloatingToolsBrushSurfacePressed}",
            menuItemStyle.ToString());
        Assert.Contains(
            "{DynamicResource FloatingToolsBrushBorderFocus}",
            menuItemStyle.ToString());
        Assert.Equal(
            "{StaticResource FloatingToolsSharedButtonBaseStyle}",
            (string?)toolbarButtonStyle.Attribute("BasedOn"));
        Assert.Equal(
            "{StaticResource FloatingToolsSharedButtonBaseStyle}",
            (string?)overflowButtonStyle.Attribute("BasedOn"));
        Assert.Empty(document.Descendants(Presentation + "TranslateTransform"));
        Assert.Empty(document.Descendants().Where(element => element.Name.LocalName.EndsWith("RenderTransform")));
    }

    [Fact]
    public void ToolbarAndPanelToolTips_UseTheSharedToolTipStyle()
    {
        foreach (var view in new[] { "ToolbarWindow.xaml", "PanelWindow.xaml" })
        {
            var style = FindImplicitStyle(LoadView(view), "{x:Type ToolTip}");

            Assert.Equal(
                "{StaticResource FloatingToolsSharedToolTipStyle}",
                (string?)style.Attribute("BasedOn"));
        }
    }

    [Fact]
    public void PanelButtonsAndSizeToggle_UseSharedChromeAndOneHitTarget()
    {
        var document = LoadView("PanelWindow.xaml");
        var buttons = document.Descendants(Presentation + "Button").ToArray();
        var sizeButton = buttons.Single(button =>
            (string?)button.Attribute(X + "Name") == "PanelSizeButton");
        var toggleStyle = FindStyle(document, "PanelSizeToggleButtonStyle");

        // Tools, size, close and settings, plus Previous/Next tool and the undo notice's Undo.
        Assert.Equal(Enum.GetValues<ToolId>().Length + 6, buttons.Length);
        foreach (var name in new[] { "LeftToolButton", "RightToolButton", "UndoNoticeUndoButton" })
            Assert.Equal("{StaticResource FloatingToolsSharedChromeButtonStyle}",
                (string?)buttons.Single(button => (string?)button.Attribute(X + "Name") == name).Attribute("Style"));
        Assert.Empty(document.Descendants(Presentation + "ContextMenu"));
        Assert.Empty(sizeButton.Descendants(Presentation + "Button"));
        Assert.Empty(sizeButton.Descendants(Presentation + "ToggleButton"));
        Assert.DoesNotContain("▣", sizeButton.ToString());
        Assert.Equal("32", (string?)sizeButton.Attribute("Width"));
        Assert.Equal("32", (string?)sizeButton.Attribute("Height"));
        Assert.Equal("PanelSizeButton_OnClick", (string?)sizeButton.Attribute("Click"));
        Assert.Equal("{StaticResource PanelSizeToggleButtonStyle}",
            (string?)sizeButton.Attribute("Style"));
        Assert.Equal("{StaticResource FloatingToolsSharedChromeButtonStyle}",
            (string?)toggleStyle.Attribute("BasedOn"));
        Assert.DoesNotContain(toggleStyle.Descendants(Presentation + "Setter"),
            setter => (string?)setter.Attribute("Property") == "controls:InteractionState.IsSelected");

        var tileButtons = buttons
            .Where(button => (string?)button.Attribute("Command") == "{Binding SelectToolCommand}")
            .ToArray();
        Assert.Equal(Enum.GetValues<ToolId>().Length, tileButtons.Length);
        Assert.All(tileButtons, button => Assert.Equal(
            "{StaticResource FloatingToolsSharedToolTileButtonStyle}",
            (string?)button.Attribute("Style")));
        Assert.All(buttons.Except(tileButtons).Except([sizeButton]), button =>
            Assert.Equal("{StaticResource FloatingToolsSharedChromeButtonStyle}",
                (string?)button.Attribute("Style")));
    }

    [Fact]
    public void PanelChromeButtons_UseTheExistingRoundedSurfaceForHoverAndPress()
    {
        var panel = LoadView("PanelWindow.xaml");
        var buttons = panel.Descendants(Presentation + "Button").ToArray();
        var size = buttons.Single(button =>
            (string?)button.Attribute(X + "Name") == "PanelSizeButton");
        var closeButtons = buttons.Where(button =>
            (string?)button.Attribute("Click") == "CloseButton_OnClick").ToArray();
        Assert.Equal(2, closeButtons.Length);
        Assert.Equal("{StaticResource PanelSizeToggleButtonStyle}",
            (string?)size.Attribute("Style"));
        Assert.All(closeButtons, button => Assert.Equal(
            "{StaticResource FloatingToolsSharedChromeButtonStyle}",
            (string?)button.Attribute("Style")));

        var shared = XDocument.Load(Path.Combine(FindSolutionRoot(),
            "src", "FloatingTools.App", "SharedUi", "Styles", "Buttons.xaml"));
        var chrome = FindStyle(shared, "FloatingToolsSharedChromeButtonStyle");
        var surface = chrome.Descendants(Presentation + "Border")
            .Single(border => (string?)border.Attribute(X + "Name") == "ButtonSurface");
        Assert.Equal("{StaticResource FloatingToolsRadiusControl}",
            (string?)surface.Attribute("CornerRadius"));
        foreach (var (state, brush) in new[]
        {
            ("IsMouseOver", "FloatingToolsBrushSurfaceHover"),
            ("IsPressed", "FloatingToolsBrushSurfacePressed")
        })
        {
            var trigger = chrome.Descendants(Presentation + "Trigger")
                .Single(item => (string?)item.Attribute("Property") == state);
            var setter = trigger.Elements(Presentation + "Setter").Single();
            Assert.Equal("ButtonSurface", (string?)setter.Attribute("TargetName"));
            Assert.Equal("Background", (string?)setter.Attribute("Property"));
            Assert.Equal("{DynamicResource " + brush + "}",
                (string?)setter.Attribute("Value"));
        }
        Assert.Equal("{StaticResource FloatingToolsSharedButtonBaseStyle}",
            (string?)chrome.Attribute("BasedOn"));
    }

    [Fact]
    public void ToolTileButtonStyle_IsBasedOnSharedBaseAndUsesTheControlCornerRadius()
    {
        var document = XDocument.Load(Path.Combine(
            FindSolutionRoot(), "src", "FloatingTools.App", "SharedUi", "Styles", "Buttons.xaml"));
        var style = FindStyle(document, "FloatingToolsSharedToolTileButtonStyle");
        var surface = style.Descendants(Presentation + "Border")
            .Single(border => (string?)border.Attribute(X + "Name") == "ButtonSurface");

        Assert.Equal(
            "{StaticResource FloatingToolsSharedButtonBaseStyle}",
            (string?)style.Attribute("BasedOn"));
        Assert.Equal(
            "{StaticResource FloatingToolsRadiusControl}",
            (string?)surface.Attribute("CornerRadius"));
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfaceHover}",
            style.Descendants(Presentation + "Trigger")
                .Single(trigger => (string?)trigger.Attribute("Property") == "IsMouseOver")
                .Elements(Presentation + "Setter")
                .Single()
                .Attribute("Value")?.Value);
        Assert.Equal(
            "{DynamicResource FloatingToolsBrushSurfacePressed}",
            style.Descendants(Presentation + "Trigger")
                .Single(trigger => (string?)trigger.Attribute("Property") == "IsPressed")
                .Elements(Presentation + "Setter")
                .Single()
                .Attribute("Value")?.Value);
        Assert.DoesNotContain(style.Descendants(Presentation + "Trigger"),
            trigger => (string?)trigger.Attribute("Property") == "IsKeyboardFocused");
        Assert.Contains(style.Descendants(Presentation + "Trigger"),
            trigger => (string?)trigger.Attribute("Property") == "controls:InteractionState.IsSelected");
    }

    [Fact]
    public void ToolTiles_UseTheFixedFortyFourSizeWithATwoPixelMargin()
    {
        var document = LoadView("PanelWindow.xaml");
        var tileButtons = document.Descendants(Presentation + "Button")
            .Where(button => (string?)button.Attribute("Command") == "{Binding SelectToolCommand}")
            .ToArray();

        Assert.Equal(Enum.GetValues<ToolId>().Length, tileButtons.Length);
        Assert.All(tileButtons, button =>
        {
            Assert.Equal("44", (string?)button.Attribute("Width"));
            Assert.Equal("44", (string?)button.Attribute("Height"));
            Assert.Equal("2", (string?)button.Attribute("Margin"));
        });
    }

    [Fact]
    public void PanelSizeToggle_UsesActionTemplatesAndAccessibleLabels()
    {
        var panel = LoadView("PanelWindow.xaml");
        var style = FindStyle(panel, "PanelSizeToggleButtonStyle");
        var trigger = style.Descendants(Presentation + "DataTrigger").Single();
        Assert.Equal("{Binding ActiveToolPanelSize}",
            (string?)trigger.Attribute("Binding"));
        Assert.Equal("{x:Static models:PanelSizePreset.Large}",
            (string?)trigger.Attribute("Value"));
        Assert.Equal("{StaticResource PanelSizeExpandIconTemplate}",
            GetSetterValue(style, "ContentTemplate"));
        Assert.Equal("Use large panel", GetSetterValue(style, "ToolTip"));
        Assert.Equal("Use large panel", GetSetterValue(style, "AutomationProperties.Name"));
        Assert.Equal("{StaticResource PanelSizeShrinkIconTemplate}",
            GetSetterValue(trigger, "ContentTemplate"));
        Assert.Equal("Use standard panel", GetSetterValue(trigger, "ToolTip"));
        Assert.Equal("Use standard panel",
            GetSetterValue(trigger, "AutomationProperties.Name"));

        var icons = XDocument.Load(Path.Combine(FindSolutionRoot(),
            "src", "FloatingTools.App", "Resources", "SharedWindowStyles.xaml"));
        foreach (var key in new[] { "PanelSizeExpandIconTemplate", "PanelSizeShrinkIconTemplate" })
        {
            var icon = icons.Descendants(Presentation + "DataTemplate")
                .Single(template => (string?)template.Attribute(X + "Key") == key);
            var viewbox = Assert.Single(icon.Elements(Presentation + "Viewbox"));
            var path = Assert.Single(viewbox.Descendants(Presentation + "Path"));
            Assert.Equal("18", (string?)viewbox.Attribute("Width"));
            Assert.Equal("18", (string?)viewbox.Attribute("Height"));
            Assert.Equal("24", (string?)path.Attribute("Width"));
            Assert.Equal("24", (string?)path.Attribute("Height"));
            Assert.Null(path.Attribute("Fill"));
            Assert.Equal("{DynamicResource FloatingToolsBrushForegroundPrimary}",
                (string?)path.Attribute("Stroke"));
        }
    }

    [Fact]
    public void PanelChrome_PreservesItsLocalHeaderSurfaceAndSharedBaseTokens()
    {
        var document = LoadView("PanelWindow.xaml");
        var panels = document.Descendants(Presentation + "Border")
            .Where(border =>
                (string?)border.Attribute(X + "Name") is "ToolMenuPanel" or "ActiveToolPanel")
            .ToArray();
        var headers = document.Descendants(Presentation + "Border")
            .Where(border =>
                (string?)border.Attribute(X + "Name") is "ToolMenuHeader" or "ActiveToolHeader")
            .ToArray();

        Assert.Equal(2, panels.Length);
        Assert.Equal(2, headers.Length);
        Assert.All(
            panels,
            panel => Assert.Equal(
                "{DynamicResource FloatingToolsBrushSurfaceBase}",
                (string?)panel.Attribute("Background")));
        Assert.All(headers, header =>
        {
            Assert.Equal(
                "{DynamicResource FloatingToolsBrushSurfaceHeader}",
                (string?)header.Attribute("Background"));
            // The tool header's divider is a style, so its rule can take the active tool's hue (FT-05);
            // the plain divider is the style's default.
            var divider = (string?)header.Attribute("BorderBrush")
                ?? header.Descendants(Presentation + "Setter")
                    .First(setter => (string?)setter.Attribute("Property") == "BorderBrush")
                    .Attribute("Value")?.Value;
            Assert.Equal("{DynamicResource FloatingToolsBrushBorderDivider}", divider);
        });
    }

    [Fact]
    public void PanelActiveContent_UsesTheDockDerivedCornerClip()
    {
        var xaml = File.ReadAllText(FindViewPath("PanelWindow.xaml"));
        var code = File.ReadAllText(FindViewPath("PanelWindow.xaml.cs"));

        Assert.Contains("x:Name=\"ActiveToolContent\"", xaml);
        Assert.Contains("SizeChanged=\"ActiveToolContent_OnSizeChanged\"", xaml);
        Assert.Contains("PanelChromeCornerRadiusCalculator.Calculate(", code);
        Assert.Contains("DesignRadius.Outer(this)", code);
        Assert.Contains("ActiveToolContent.Clip = geometry", code);
    }

    private static XElement FindImplicitStyle(XDocument document, string targetType) =>
        document.Descendants(Presentation + "Style")
            .Single(style =>
                (string?)style.Attribute("TargetType") == targetType
                && style.Attribute(X + "Key") is null);

    private static XElement FindStyle(XDocument document, string key) =>
        document.Descendants(Presentation + "Style")
            .Single(style => (string?)style.Attribute(X + "Key") == key);

    private static string? GetSetterValue(XElement style, string property) =>
        (string?)style.Elements(Presentation + "Setter")
            .Single(setter => (string?)setter.Attribute("Property") == property)
            .Attribute("Value");

    private static XDocument LoadView(string fileName) =>
        XDocument.Load(FindViewPath(fileName));

    private static string FindViewPath(string fileName) =>
        Path.Combine(FindSolutionRoot(), "src", "FloatingTools.App", "Views", fileName);

    private static string FindSolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FloatingTools.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate the FloatingTools solution.");
    }
}
