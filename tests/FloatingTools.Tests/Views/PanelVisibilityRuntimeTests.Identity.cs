using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Models;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.Tests.Views;

// FT-05 Direction A: the tool hues, the selected tile, the panel header rule and mark, the accent
// Send button and the shared focus ring, checked on the real windows.
public sealed partial class PanelVisibilityRuntimeTests
{
    private static readonly ToolId[] IdentityTools =
        [ToolId.Controller, ToolId.Translation, ToolId.Notes, ToolId.QuickChat, ToolId.Calendar];

    private static IEnumerable<T> IdentityDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in IdentityDescendants<T>(child)) yield return nested;
        }
    }

    // Graphite Tint is the base Colors file, which the test application loads. Swapping replaces
    // whichever colour dictionary is current with the one a style uses in a theme.
    private static void SwapIdentityTheme(bool light) => SwapLook(AppAppearanceStyle.GraphiteTint, light);

    private static void SwapLook(AppAppearanceStyle style, bool light)
    {
        var dicts = Application.Current.Resources.MergedDictionaries;
        var old = dicts.FirstOrDefault(d => d.Source?.OriginalString.Contains("Tokens/Colors.") == true
                                          || d.Source?.OriginalString.Contains("Tokens/Appearances/") == true
                                          || d.Source?.OriginalString.Contains("Colors.Dark.xaml") == true
                                          || d.Source?.OriginalString.Contains("Colors.Light.xaml") == true);
        if (old is null) throw new InvalidOperationException("no theme dictionary");
        var index = dicts.IndexOf(old);
        dicts[index] = new ResourceDictionary
        {
            Source = FloatingTools.App.Services.ThemeService.DictionaryFor(style, light ? FloatingTools.App.Services.AppTheme.Light : FloatingTools.App.Services.AppTheme.Dark)
        };
        DrainDispatcher();
    }

    private static Color BrushColor(string key) => ((SolidColorBrush)Application.Current.FindResource(key)).Color;

    private static Color ColorOf(Brush? brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    [Theory]
    [InlineData(DockSide.Left, Dock.Left)]
    [InlineData(DockSide.Top, Dock.Top)]
    public void Identity_SelectedToolTileShowsItsHueEdgeAndTint(DockSide dock, Dock edge)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(dock, ToolId.Translation);
            harness.Toolbar.SetToolPanelVisible(true);
            DrainDispatcher();
            foreach (var tool in IdentityTools)
            {
                harness.ViewModel.SelectToolCommand.Execute(tool);
                DrainDispatcher();
                harness.Toolbar.UpdateLayout();
                foreach (var other in IdentityTools)
                {
                    var tile = (Button)harness.Toolbar.FindName($"{other}TileButton");
                    tile.ApplyTemplate();
                    var selectedEdge = (Border)tile.Template.FindName("SelectedEdge", tile);
                    var selected = other == tool;
                    Assert.Equal(selected, InteractionState.GetIsSelected(tile));
                    Assert.Equal(selected ? Visibility.Visible : Visibility.Collapsed, selectedEdge.Visibility);
                    Assert.Equal(edge, InteractionState.GetAccentEdge(tile));
                    Assert.Equal(BrushColor($"FloatingToolsBrushTool{other}"), ColorOf(InteractionState.GetAccentBrush(tile)));
                    Assert.Equal(BrushColor($"FloatingToolsBrushTool{other}Tint"), ColorOf(InteractionState.GetAccentTintBrush(tile)));
                    if (!selected) continue;
                    var surface = IdentityDescendants<Border>(tile).First(b => b.Name == "ButtonBorder");
                    Assert.Equal(BrushColor($"FloatingToolsBrushTool{other}Tint"), ColorOf(surface.Background));
                    Assert.Equal(edge == Dock.Top ? VerticalAlignment.Top : VerticalAlignment.Stretch, selectedEdge.VerticalAlignment);
                    // The hit target is untouched: the edge is decoration, the tile stays 48 x 48.
                    Assert.Equal(48, tile.Width);
                    Assert.Equal(48, tile.Height);
                    Assert.False(selectedEdge.IsHitTestVisible);
                }
            }
        });

    [Fact]
    public void Identity_TheCubeKeepsItsShape_AndHasNoDecorativeCornerFlag()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
            var cube = (Button)harness.Toolbar.FindName("MainTileButton");
            Assert.Equal(48, cube.Width);
            Assert.Equal(48, cube.Height);
            Assert.Null(harness.Toolbar.FindName("CubeAccentFlag"));
        });

    [Fact]
    public void Identity_PanelHeaderRuleAndToolMarkFollowTheActiveTool()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
            var header = (Border)harness.Panel.FindName("ActiveToolHeader");
            foreach (var tool in IdentityTools)
            {
                harness.ViewModel.SelectToolCommand.Execute(tool);
                DrainDispatcher();
                Assert.Equal(BrushColor($"FloatingToolsBrushTool{tool}"), ColorOf(header.BorderBrush));
                Assert.Equal(2, header.BorderThickness.Bottom);
                var view = (DependencyObject)harness.Fixture.HostContent(tool)!;
                var toolHeader = IdentityDescendants<ToolHeaderControl>(view).First();
                Assert.Equal(BrushColor($"FloatingToolsBrushTool{tool}"), ColorOf(toolHeader.MarkBrush));
            }

            // Settings is not a tool: the plain 1 px divider returns.
            harness.ViewModel.OpenApplicationSettingsCommand.Execute(null);
            DrainDispatcher();
            Assert.Equal(1, header.BorderThickness.Bottom);
            Assert.Equal(BrushColor("FloatingToolsBrushBorderDivider"), ColorOf(header.BorderBrush));
        });

    [Theory]
    [InlineData(FlowDirection.LeftToRight, "Notes")]
    [InlineData(FlowDirection.RightToLeft, "שלום")]
    public void Identity_HeaderMarkSitsAtTheStartEdgeNextToTheTitle(FlowDirection direction, string title)
        => WpfTestApplication.Run(() =>
        {
            var header = new ToolHeaderControl
            {
                Title = title,
                FlowDirection = direction,
                TitleFlowDirection = direction,
                TitleHorizontalAlignment = HorizontalAlignment.Left,
                MarkBrush = Brushes.Red,
                Style = (Style)Application.Current.FindResource("FloatingToolsSharedToolHeaderStyle")
            };
            var window = new Window { Content = header, Width = 300, Height = 100, WindowStyle = WindowStyle.None, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                var mark = IdentityDescendants<Border>(header).First(b => b.Name == "ToolMark");
                var text = IdentityDescendants<TextBlock>(header).First(t => t.Text == title);
                Assert.Equal(Visibility.Visible, mark.Visibility);
                Assert.Equal(7, mark.Width);
                Assert.Equal(7, mark.Height);
                var markBox = mark.TransformToAncestor(header).TransformBounds(new Rect(mark.RenderSize));
                var textBox = text.TransformToAncestor(header).TransformBounds(new Rect(text.RenderSize));
                // Bounds are in the header's own space, which a right-to-left header mirrors on screen, so the
                // start edge is the small-x side in both directions: the mark is first and touches the title block.
                Assert.True(markBox.Left < 16, $"{direction}: mark {markBox}");
                Assert.True(markBox.Right <= textBox.Left + 0.5 && textBox.Left - markBox.Right < 10, $"{direction}: mark {markBox} title {textBox}");
                header.MarkBrush = null;
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, mark.Visibility);
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData(ToolId.Translation, "Send for translation")]
    [InlineData(ToolId.QuickChat, "Send")]
    [InlineData(ToolId.Controller, "Send")]
    public void Identity_SendIsFilledWithTheSharedAccentAndDimsWhenItCannotSend(ToolId tool, string name)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
            harness.ViewModel.SelectToolCommand.Execute(tool);
            DrainDispatcher();
            var send = IdentityDescendants<Button>((DependencyObject)harness.Fixture.HostContent(tool)!)
                .First(b => AutomationProperties.GetName(b) == name);
            Assert.Equal(BrushColor("FloatingToolsBrushAccent"), ColorOf(send.Background));
            Assert.Equal(BrushColor("FloatingToolsBrushForegroundOnAccent"), ColorOf(send.Foreground));
            Assert.Same(Application.Current.FindResource("FloatingToolsSharedAccentFillFocusVisualStyle"), send.FocusVisualStyle);
            if (!send.IsEnabled)
                Assert.Equal((double)Application.Current.FindResource("FloatingToolsOpacityDisabled"), send.Opacity, 3);
        });

    [Fact]
    public void Identity_SharedButtonsDrawTheTwoPixelFocusRing()
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
            Assert.Equal(new Thickness(2), (Thickness)Application.Current.FindResource("FloatingToolsStrokeFocus"));
            var close = IdentityDescendants<Button>(harness.Panel)
                .First(b => AutomationProperties.GetName(b) == "Close active tool");
            var ring = Assert.IsType<Style>(close.FocusVisualStyle);
            var template = ((Setter)ring.Setters.Single(s => s is Setter { Property: var p } && p == Control.TemplateProperty)).Value;
            var border = (Border)((ControlTemplate)template).LoadContent();
            Assert.Equal(new Thickness(2), border.BorderThickness);
            Assert.Equal(BrushColor("FloatingToolsBrushBorderFocus"), ColorOf(border.BorderBrush));
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Identity_ToolGlyphsHaveDistinctSilhouettesAtTwentyTwoPixels(bool light)
        => WpfTestApplication.Run(() =>
        {
            using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
            SwapIdentityTheme(light);
            var masks = IdentityTools.ToDictionary(t => t, t => GlyphMask(t));
            foreach (var a in IdentityTools)
            {
                Assert.True(masks[a].Count(on => on) >= 40, $"{a} glyph has ink");
                foreach (var b in IdentityTools.Where(b => b > a))
                {
                    var overlap = Overlap(masks[a], masks[b]);
                    Assert.True(overlap < 0.62, $"{a} vs {b} silhouette overlap {overlap:F2}");
                }
            }
            SwapIdentityTheme(false);
        });

    // The glyph's ink on a 22 x 22 pixel grid, hue ignored: this is what greyscale leaves.
    private static bool[] GlyphMask(ToolId tool)
    {
        var presenter = new ContentControl
        {
            Width = 22,
            Height = 22,
            ContentTemplate = (DataTemplate)Application.Current.FindResource($"{tool}IconTemplate"),
            Content = new object()
        };
        presenter.Measure(new Size(22, 22));
        presenter.Arrange(new Rect(0, 0, 22, 22));
        presenter.UpdateLayout();
        var bitmap = new RenderTargetBitmap(22, 22, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(presenter);
        var pixels = new byte[22 * 22 * 4];
        bitmap.CopyPixels(pixels, 22 * 4, 0);
        return Enumerable.Range(0, 22 * 22).Select(i => pixels[i * 4 + 3] > 90).ToArray();
    }

    private static double Overlap(bool[] a, bool[] b)
    {
        var both = 0;
        var either = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] && b[i]) both++;
            if (a[i] || b[i]) either++;
        }
        return either == 0 ? 1 : (double)both / either;
    }
}
