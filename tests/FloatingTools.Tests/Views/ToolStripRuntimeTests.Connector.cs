using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.Tests.Views;

/// <summary>The three-dots connector: a fill-only extension of MAIN whose rectangle never moves.</summary>
public sealed partial class ToolStripRuntimeTests
{
    private static readonly DependencyPropertyKey MouseOverKey =
        (DependencyPropertyKey)typeof(UIElement)
            .GetField("IsMouseOverPropertyKey", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

    private static readonly MethodInfo SetPressed =
        typeof(ButtonBase).GetMethod("SetIsPressed", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static TheoryData<DockSide, TopOpeningDirection> ConnectorDocks => new()
    {
        { DockSide.Left, TopOpeningDirection.Right },
        { DockSide.Right, TopOpeningDirection.Right },
        { DockSide.Top, TopOpeningDirection.Right },
        { DockSide.Top, TopOpeningDirection.Left }
    };

    private sealed class ConnectorProbe(ToolbarWindowHandle window)
    {
        public Button Main => window.Main;
        public Button Chevron => window.Chevron;
        public Border ChevronSurface => (Border)Chevron.Template.FindName("ButtonBorder", Chevron);
        public Border MainSurface => (Border)Main.Template.FindName("ButtonBorder", Main);
        public UIElement Glyph => (UIElement)Chevron.Template.FindName("GlyphHost", Chevron);
        public Color Fill => ((SolidColorBrush)ChevronSurface.Background).Color;

        public Rect Layout => new(Canvas.GetLeft(Chevron), Canvas.GetTop(Chevron),
            Chevron.Width, Chevron.Height);

        public Rect MainLayout => new(Canvas.GetLeft(window.MainHost), Canvas.GetTop(window.MainHost),
            window.MainHost.Width, window.MainHost.Height);

        public Rect HitSurface => new(Canvas.GetLeft(window.HitSurface), Canvas.GetTop(window.HitSurface),
            window.HitSurface.Width, window.HitSurface.Height);

        public Rect RenderedChevron => Bounds(ChevronSurface);
        public Rect RenderedMain => Bounds(MainSurface);

        private Rect Bounds(FrameworkElement element) =>
            element.TransformToAncestor(window.Block).TransformBounds(new Rect(element.RenderSize));

        public void Hover(bool on)
        {
            Chevron.SetValue(MouseOverKey, on);
        }

        public void Press(bool on) => SetPressed.Invoke(Chevron, [on]);

        public void Click()
        {
            Chevron.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.Toolbar.UpdateLayout();
        }
    }

    private sealed record ToolbarWindowHandle(
        FloatingTools.App.Views.ToolbarWindow Toolbar)
    {
        public Button Main => (Button)Toolbar.FindName("MainTileButton");
        public Button Chevron => (Button)Toolbar.FindName("ToolsMenuButton");
        public Grid MainHost => (Grid)Toolbar.FindName("CubeShadowClip");
        public Border HitSurface => (Border)Toolbar.FindName("ChevronHitSurface");
        public FrameworkElement Block => (FrameworkElement)Toolbar.FindName("ToolbarBlock");
    }

    // The opening direction follows the UI language, so a Left opening needs Hebrew.
    private static Fixture NewFixture(DockSide dock, TopOpeningDirection opening) =>
        opening == TopOpeningDirection.Left
            ? new Fixture(dock, opening, ApplicationLanguageMode.Hebrew, "he-IL")
            : new Fixture(dock, opening);

    private static Color Resource(string key, FrameworkElement owner) =>
        ((SolidColorBrush)owner.FindResource(key)).Color;

    private static double RadiusOf(FrameworkElement owner) =>
        ((CornerRadius)owner.FindResource("FloatingToolsRadiusOuter")).TopLeft;

    private static double Gap(Rect a, Rect b) => Math.Max(
        Math.Max(0, Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right)),
        Math.Max(0, Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom)));

    [Theory]
    [MemberData(nameof(ConnectorDocks))]
    public void ConnectorStates_FollowTheMatrixWithoutMovingOrOpeningAGap(
        DockSide dock, TopOpeningDirection opening)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = NewFixture(dock, opening);
            var toolbar = fixture.Toolbar;
            toolbar.Show();
            toolbar.UpdateLayout();
            var probe = new ConnectorProbe(new ToolbarWindowHandle(toolbar));
            var radius = RadiusOf(toolbar);
            var hover = Resource("FloatingToolsBrushSurfaceHover", toolbar);
            var pressed = Resource("FloatingToolsBrushSurfacePressed", toolbar);
            var selected = Resource("FloatingToolsBrushSurfaceSelected", toolbar);

            CornerRadius MainCorners(bool connectorPresent, bool expanded = false) =>
                ToolStripCornerCalculator.Calculate(dock,
                    ToolStripLayoutCalculator.Calculate(dock, opening, expanded, 4),
                    radius, connectorPresent, null).Main;
            CornerRadius ChevronCorners(bool expanded = false) =>
                ToolStripCornerCalculator.Calculate(dock,
                    ToolStripLayoutCalculator.Calculate(dock, opening, expanded, 4),
                    radius, true, null).Chevron;

            // IDLE: invisible but laid out; MAIN keeps its exposed rounding.
            var layout = probe.Layout;
            var mainLayout = probe.MainLayout;
            var hit = probe.HitSurface;
            Assert.Equal(0, probe.Fill.A);
            Assert.Equal(0d, probe.Glyph.Opacity);
            Assert.Equal(Visibility.Visible, probe.Chevron.Visibility);
            Assert.True(probe.Chevron.IsHitTestVisible);
            Assert.Equal(MainCorners(false), probe.MainSurface.CornerRadius);
            Assert.NotEqual(MainCorners(false), MainCorners(true));

            // HOVER: filled, glyph visible, MAIN squares against it in the same step.
            probe.Hover(true);
            Assert.Equal(hover, probe.Fill);
            Assert.Equal(1d, probe.Glyph.Opacity);
            Assert.Equal(MainCorners(true), probe.MainSurface.CornerRadius);
            Assert.Equal(ChevronCorners(), probe.ChevronSurface.CornerRadius);
            Assert.Equal(layout, probe.Layout);
            var hoverRendered = probe.RenderedChevron;
            var mainRendered = probe.RenderedMain;
            Assert.Equal(0, Gap(mainRendered, hoverRendered), 3);

            // PRESSED: same rectangles, stronger fill, nothing shifts.
            probe.Press(true);
            Assert.Equal(pressed, probe.Fill);
            Assert.Equal(1d, probe.Glyph.Opacity);
            Assert.Equal(MainCorners(true), probe.MainSurface.CornerRadius);
            Assert.Equal(layout, probe.Layout);
            Assert.Equal(mainLayout, probe.MainLayout);
            Assert.Equal(hoverRendered, probe.RenderedChevron);
            Assert.Equal(mainRendered, probe.RenderedMain);
            Assert.Equal(0, Gap(probe.RenderedMain, probe.RenderedChevron), 3);
            Assert.True(probe.ChevronSurface.RenderTransform.Value.IsIdentity);
            Assert.True(probe.Chevron.RenderTransform.Value.IsIdentity);
            Assert.True(probe.Glyph.RenderTransform.Value.IsIdentity);
            probe.Press(false);
            Assert.Equal(hover, probe.Fill);

            // OPEN: click opens the tool strip; the connector stays selected after the pointer leaves.
            probe.Click();
            Assert.True(toolbar.IsToolStripExpanded);
            Assert.Equal(selected, probe.Fill);
            probe.Hover(false);
            Assert.Equal(selected, probe.Fill);
            Assert.Equal(1d, probe.Glyph.Opacity);
            Assert.Equal(MainCorners(true, expanded: true), probe.MainSurface.CornerRadius);
            var openLayout = probe.Layout;
            var openMain = probe.MainLayout;
            var openRendered = probe.RenderedChevron;
            Assert.Equal(
                ToolStripLayoutCalculator.Calculate(dock, opening, true, 4).ChevronCell.X, openLayout.X);
            Assert.Equal(openLayout.X - openMain.X, layout.X - mainLayout.X);
            Assert.Equal(openLayout.Y - openMain.Y, layout.Y - mainLayout.Y);
            Assert.Equal(0, Gap(probe.RenderedMain, probe.RenderedChevron), 3);

            // OPEN + HOVER: stays selected, no geometry change.
            probe.Hover(true);
            Assert.Equal(selected, probe.Fill);
            Assert.Equal(openLayout, probe.Layout);
            Assert.Equal(openRendered, probe.RenderedChevron);
            Assert.Equal(MainCorners(true, expanded: true), probe.MainSurface.CornerRadius);
            probe.Hover(false);

            // CLOSE: back to invisible idle with MAIN's exposed rounding restored.
            probe.Click();
            Assert.False(toolbar.IsToolStripExpanded);
            Assert.Equal(0, probe.Fill.A);
            Assert.Equal(0d, probe.Glyph.Opacity);
            Assert.Equal(MainCorners(false), probe.MainSurface.CornerRadius);
            Assert.Equal(layout, probe.Layout);
            Assert.Equal(mainLayout, probe.MainLayout);

            // The alpha-1 native hit surface never moved, resized or changed alpha.
            Assert.Equal(hit, probe.HitSurface);
            Assert.Equal(layout, probe.HitSurface);
            Assert.Equal((byte)1, ((SolidColorBrush)((Border)toolbar.FindName("ChevronHitSurface")).Background).Color.A);
            Assert.False(((Border)toolbar.FindName("ChevronHitSurface")).IsHitTestVisible);
        });

    [Theory]
    [MemberData(nameof(ConnectorDocks))]
    public void ConnectorRect_IsIdenticalAcrossIdleHoverPressedAndPressedWhileOpen(
        DockSide dock, TopOpeningDirection opening)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = NewFixture(dock, opening);
            var toolbar = fixture.Toolbar;
            toolbar.Show();
            toolbar.UpdateLayout();
            var probe = new ConnectorProbe(new ToolbarWindowHandle(toolbar));
            var idle = (probe.Layout, probe.RenderedChevron, probe.ChevronSurface.ActualWidth,
                probe.ChevronSurface.ActualHeight);

            foreach (var step in new Action[]
            {
                () => probe.Hover(true), () => probe.Press(true), () => probe.Press(false),
                () => probe.Hover(false)
            })
            {
                step();
                Assert.Equal(idle, (probe.Layout, probe.RenderedChevron,
                    probe.ChevronSurface.ActualWidth, probe.ChevronSurface.ActualHeight));
            }
        });

    [Theory]
    [MemberData(nameof(ConnectorDocks))]
    public void KeyboardDiscovery_RevealsTheConnectorButOpenStillDominates(
        DockSide dock, TopOpeningDirection opening)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = NewFixture(dock, opening);
            var toolbar = fixture.Toolbar;
            toolbar.Show();
            toolbar.UpdateLayout();
            var probe = new ConnectorProbe(new ToolbarWindowHandle(toolbar));
            var radius = RadiusOf(toolbar);
            var layout = ToolStripLayoutCalculator.Calculate(dock, opening, false, 4);
            var idleMain = ToolStripCornerCalculator.Calculate(dock, layout, radius, false, null).Main;
            var presentMain = ToolStripCornerCalculator.Calculate(dock, layout, radius, true, null).Main;

            // Focus caused by the mouse is not discovery.
            toolbar.NoteConnectorKeyboardFocus(focused: true, byKeyboard: false);
            Assert.Equal(0, probe.Fill.A);
            Assert.Equal(idleMain, probe.MainSurface.CornerRadius);

            toolbar.NoteConnectorKeyboardFocus(focused: true, byKeyboard: true);
            Assert.Equal(Resource("FloatingToolsBrushSurfaceHover", toolbar), probe.Fill);
            Assert.Equal(1d, probe.Glyph.Opacity);
            Assert.Equal(presentMain, probe.MainSurface.CornerRadius);

            probe.Click();
            Assert.Equal(Resource("FloatingToolsBrushSurfaceSelected", toolbar), probe.Fill);

            probe.Click();
            toolbar.NoteConnectorKeyboardFocus(focused: false, byKeyboard: false);
            Assert.Equal(0, probe.Fill.A);
            Assert.Equal(idleMain, probe.MainSurface.CornerRadius);
        });

    [Theory]
    [MemberData(nameof(ConnectorDocks))]
    public void MainPress_NeverMovesMain_AndLeavesNoSeamWithThePresentOrOpenConnector(
        DockSide dock, TopOpeningDirection opening)
        => WpfTestApplication.Run(() =>
        {
            using var fixture = NewFixture(dock, opening);
            var toolbar = fixture.Toolbar;
            toolbar.Show();
            toolbar.UpdateLayout();
            var probe = new ConnectorProbe(new ToolbarWindowHandle(toolbar));
            var pressedFill = Resource("FloatingToolsBrushSurfacePressed", toolbar);

            void AssertMainStaysPut(string state)
            {
                var layout = probe.MainLayout;
                var rendered = probe.RenderedMain;
                var connector = probe.RenderedChevron;
                SetPressed.Invoke(probe.Main, [true]);
                Assert.Equal(pressedFill, ((SolidColorBrush)probe.MainSurface.Background).Color);
                Assert.Equal(layout, probe.MainLayout);
                Assert.Equal(rendered, probe.RenderedMain);
                Assert.Equal(connector, probe.RenderedChevron);
                Assert.True(probe.MainSurface.RenderTransform.Value.IsIdentity, state);
                Assert.True(probe.Main.RenderTransform.Value.IsIdentity, state);
                Assert.Equal(0, Gap(probe.RenderedMain, probe.RenderedChevron), 3);
                SetPressed.Invoke(probe.Main, [false]);
                Assert.Equal(rendered, probe.RenderedMain);
            }

            AssertMainStaysPut("idle");
            probe.Hover(true);
            AssertMainStaysPut("connector present");
            probe.Hover(false);
            probe.Click();
            Assert.True(toolbar.IsToolStripExpanded);
            AssertMainStaysPut("connector open");
        });

    [Fact]
    public void ConnectorStyle_HasNoPressedShift_AndHidesOnlyTheGlyphWhenIdle()
    {
        var document = System.Xml.Linq.XDocument.Load(
            Path.Combine(RepositoryRoot(), "src", "FloatingTools.App", "Views", "ToolbarWindow.xaml"));
        XNamespaceHolder.Load(document, out var p, out var x);
        var style = document.Descendants(p + "Style")
            .Single(element => (string?)element.Attribute(x + "Key") == "OverflowButtonStyle");
        var text = style.ToString();

        Assert.DoesNotContain("TranslateTransform", text);
        Assert.DoesNotContain("RenderTransform", text);
        Assert.DoesNotContain("Visibility", text);
        Assert.DoesNotContain("Margin", text);
        Assert.DoesNotContain("Padding", text);
        Assert.DoesNotContain("BorderThickness", text);
        Assert.Contains("x:Name=\"GlyphHost\"", text);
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

    private static class XNamespaceHolder
    {
        public static void Load(System.Xml.Linq.XDocument document,
            out System.Xml.Linq.XNamespace presentation, out System.Xml.Linq.XNamespace xaml)
        {
            presentation = document.Root!.Name.Namespace;
            xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        }
    }
}
