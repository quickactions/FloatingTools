using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.Tests.Views;

// FT-05 appearance styles on the real windows: the selected tile, the header mark, the narrow
// Translation row. The colour files themselves are covered by AppearanceStyleTokenTests.
public sealed partial class PanelVisibilityRuntimeTests
{
    public static TheoryData<AppAppearanceStyle, bool> AppearanceLooks
    {
        get
        {
            var data = new TheoryData<AppAppearanceStyle, bool>();
            foreach (var style in Enum.GetValues<AppAppearanceStyle>())
                foreach (var light in new[] { false, true })
                    data.Add(style, light);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(AppearanceLooks))]
    public void Appearance_SelectedTileAndHeaderMarkFollowTheStyle(AppAppearanceStyle style, bool light)
        => WpfTestApplication.Run(() =>
        {
            try
            {
                using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
                SwapLook(style, light);
                harness.Toolbar.SetToolPanelVisible(true);
                DrainDispatcher();
                foreach (var tool in IdentityTools)
                {
                    harness.ViewModel.SelectToolCommand.Execute(tool);
                    DrainDispatcher();
                    harness.Toolbar.UpdateLayout();
                    var tile = (Button)harness.Toolbar.FindName($"{tool}TileButton");
                    tile.ApplyTemplate();
                    var outline = IdentityDescendants<Border>(tile).First(b => b.Name == "SelectedOutline");
                    Assert.Equal(BrushColor("FloatingToolsBrushToolSelectedOutline"), ColorOf(outline.BorderBrush));
                    Assert.Equal(BrushColor($"FloatingToolsBrushTool{tool}Tint"),
                        ColorOf(IdentityDescendants<Border>(tile).First(b => b.Name == "ButtonBorder").Background));
                    // Selection must read without colour in Mono: shape (edge + outline) carries it.
                    if (style == AppAppearanceStyle.Mono)
                    {
                        Assert.NotEqual(Colors.Transparent, ColorOf(outline.BorderBrush));
                        Assert.NotEqual(Colors.Transparent, BrushColor($"FloatingToolsBrushTool{tool}"));
                    }
                }

                // The decorative dot beside a tool's sub-header title belongs to Graphite Tint alone.
                harness.ViewModel.SelectToolCommand.Execute(ToolId.Notes);
                DrainDispatcher();
                var notesView = (DependencyObject)harness.Fixture.HostContent(ToolId.Notes)!;
                var mark = IdentityDescendants<Border>(notesView).First(b => b.Name == "ToolMark");
                Assert.Equal(style == AppAppearanceStyle.GraphiteTint ? Visibility.Visible : Visibility.Collapsed, mark.Visibility);
            }
            finally
            {
                SwapLook(AppAppearanceStyle.GraphiteTint, false);
            }
        });

    [Fact]
    public void Appearance_HeaderRuleUpdatesInBothDirectionsOnAnOpenPanel()
        => WpfTestApplication.Run(() =>
        {
            try
            {
                SwapLook(AppAppearanceStyle.GraphiteTint, false);
                using var harness = CreateDockHarness(DockSide.Left, ToolId.Translation);
                var header = (Border)harness.Panel.FindName("ActiveToolHeader");
                foreach (var light in new[] { false, true })
                {
                    SwapLook(AppAppearanceStyle.GraphiteTint, light);
                    DrainDispatcher();
                    Assert.Equal(2, header.BorderThickness.Bottom);
                    SwapLook(AppAppearanceStyle.Slate, light);
                    DrainDispatcher();
                    Assert.Equal(1, header.BorderThickness.Bottom);
                    SwapLook(AppAppearanceStyle.GraphiteTint, light);
                    DrainDispatcher();
                    Assert.Equal(2, header.BorderThickness.Bottom);
                }
            }
            finally { SwapLook(AppAppearanceStyle.GraphiteTint, false); }
        });

    [Fact]
    public void Appearance_ToolGlyphsAreNeutralOutsideGraphiteTint()
        => WpfTestApplication.Run(() =>
        {
            try
            {
                SwapLook(AppAppearanceStyle.Slate, false);
                foreach (var tool in IdentityTools)
                {
                    var glyph = BrushColor($"FloatingToolsBrushToolGlyph{tool}");
                    // Cool gray, never a hue of its own: the colour belongs to the selection edge.
                    Assert.InRange(Math.Abs(glyph.R - glyph.B), 0, 40);
                }
            }
            finally
            {
                SwapLook(AppAppearanceStyle.GraphiteTint, false);
            }
        });

    [Theory]
    [InlineData(DockSide.Left, PanelSizePreset.Standard, true)]
    [InlineData(DockSide.Top, PanelSizePreset.Standard, true)]
    [InlineData(DockSide.Left, PanelSizePreset.Large, false)]
    [InlineData(DockSide.Top, PanelSizePreset.Large, false)]
    public void Translation_NarrowRowStacksDeleteAboveTheChevron_WiderRowKeepsTheTwoColumns(DockSide dock, PanelSizePreset size, bool narrow)
        => WpfTestApplication.Run(() =>
        {
            using var h = CreateDockHarness(dock, ToolId.Translation);
            h.Translation.InputText = "Hello world";
            h.Translation.SendCommand.Execute(null);
            DrainDispatcher();
            h.Toolbar.SetToolPanelVisible(true);
            h.ViewModel.SelectPanelSizeCommand.Execute(size);
            DrainDispatcher();
            Settle(h);

            var view = (FloatingTools.App.Views.TranslationToolView)h.Fixture.HostContent(ToolId.Translation)!;
            var delete = IdentityDescendants<Button>(view).First(b => b.Name == "DeleteTranslationButton");
            var chevron = IdentityDescendants<Button>(view).First(b =>
                System.Windows.Automation.AutomationProperties.GetName(b) == "Toggle translation actions");
            Rect Bounds(FrameworkElement e) => e.TransformToAncestor(view).TransformBounds(new Rect(e.RenderSize));
            var d = Bounds(delete);
            var c = Bounds(chevron);
            var source = IdentityDescendants<TextBox>(view).First(t => (t.Tag as string) == "Source");
            // What the actions take from the right of the text: one 28 px column when narrow, two when wide.
            var reserved = d.Right - Bounds(source).Right;

            Assert.True(d.Width >= 24 && d.Height >= 24, $"delete target {d}");
            Assert.True(c.Width >= 24 && c.Height >= 24, $"chevron target {c}");
            // Two separate hit targets, never overlapping.
            Assert.False(d.IntersectsWith(new Rect(c.X + 0.5, c.Y + 0.5, c.Width - 1, c.Height - 1)), $"{d} overlaps {c}");
            if (narrow)
            {
                Assert.True(view.IsNarrow, "the panel counts as narrow");
                Assert.InRange(Math.Abs((d.X + d.Width / 2) - (c.X + c.Width / 2)), 0, 1.5); // one column
                Assert.True(d.Bottom <= c.Top + 0.5, $"delete {d} above chevron {c}");
                Assert.True(reserved < 40, $"the text keeps the width: {reserved:F0} px reserved");
            }
            else
            {
                Assert.False(view.IsNarrow);
                Assert.True(d.Left >= c.Right - 0.5, $"delete {d} beside chevron {c}"); // the existing two columns
                Assert.True(reserved >= 60, $"the existing layout reserves both columns: {reserved:F0} px");
            }
        });
}
