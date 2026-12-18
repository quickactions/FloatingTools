using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using FloatingTools.App.Controls;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.SharedUi.Text;

namespace FloatingTools.Tests.SharedUi.Text;

/// <summary>
/// FloatingToolsSharedBorderedTextBoxStyle: a TextBox applies its Padding inside its text host,
/// and the template used to add the whole Padding again, so a 30-high box kept 12 for a 17-high
/// line and cut its lower part off. The template now adds only the horizontal part (the inset the
/// design already had) and centres the line. Box size and text inset are unchanged.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class BorderedTextBoxFitRuntimeTests
{
    private const string BorderedStyle = "FloatingToolsSharedBorderedTextBoxStyle";

    public static TheoryData<string, FlowDirection, double, string> Cases()
    {
        var data = new TheoryData<string, FlowDirection, double, string>();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            data.Add(theme, FlowDirection.LeftToRight, 1.0, "Hg 10.00");
            data.Add(theme, FlowDirection.RightToLeft, 1.0, "שלום גג");
            data.Add(theme, FlowDirection.LeftToRight, 0.8, "Hg 10.00");
            data.Add(theme, FlowDirection.RightToLeft, 1.4, "שלום גג");
        }

        data.Add("Light", FlowDirection.LeftToRight, 1.4, "Hg 10.00");
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheLine_FitsAndIsCentred_WithTheSameBoxAndInset(string theme, FlowDirection flow, double zoom, string text)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (box, window, root) = Show(text, flow, zoom);
            try
            {
                var host = Host(box);
                // The design's dimensions: 30 high, text 1 + 7 + 7 + 2 from the start edge.
                Assert.Equal(30, box.ActualHeight, 1);
                Assert.Equal(17, box.GetRectFromCharacterIndex(0).X, 1);
                Assert.True(host.ViewportHeight >= host.ExtentHeight - 0.5, $"viewport {host.ViewportHeight} < line {host.ExtentHeight}");

                // The caret is inside the box and the line is centred in it.
                box.Focus();
                box.CaretIndex = text.Length;
                var caret = box.GetRectFromCharacterIndex(box.CaretIndex);
                Assert.True(caret.Top >= 1 && caret.Bottom <= box.ActualHeight - 1, $"caret {caret}");
                Assert.Equal(box.ActualHeight / 2, caret.Top + caret.Height / 2, 1);

                // Rendered ink: nothing is cut at the bottom (descenders) and top and bottom gaps match.
                var ink = InkRows(root, box, BorderedInset);
                Assert.False(ink.IsEmpty);
                var bounds = Bounds(root, box);
                var topGap = ink.Top - bounds.Top;
                var bottomGap = bounds.Bottom - ink.Bottom;
                Assert.True(topGap >= 3 && bottomGap >= 3, $"ink {ink} in {bounds}");
                Assert.True(Math.Abs(topGap - bottomGap) <= 5, $"ink {ink} in {bounds}");
            }
            finally { window.Close(); }
        });

    [Theory]
    [InlineData("Light", FlowDirection.LeftToRight)]
    [InlineData("Dark", FlowDirection.RightToLeft)]
    public void TheSelection_CoversTheWholeLine_InsideTheBox(string theme, FlowDirection flow)
        => WpfTestApplication.RunInTheme(theme, () =>
        {
            var (box, window, root) = Show(flow == FlowDirection.RightToLeft ? "שלום גג" : "Hg 10.00", flow, 1);
            try
            {
                // The selection is drawn only for the focused box of the active window, in the window's
                // adorner layer, so the window is activated and rendered from its root.
                window.Activate();
                box.Focus();
                Settle(window);
                Assert.True(box.IsKeyboardFocused);
                var surface = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
                var before = RenderDirect(surface);
                box.SelectAll();
                Settle(window);
                Assert.Equal(box.Text, box.SelectedText);
                var changed = Difference(before, RenderDirect(surface), Bounds(surface, box), BorderedInset);
                Assert.False(changed.IsEmpty);
                var line = Host(box).ExtentHeight;
                Assert.True(changed.Height >= line - 3, $"selection {changed.Height} of {line}");
                var bounds = Bounds(surface, box);
                Assert.True(changed.Top > bounds.Top && changed.Bottom < bounds.Bottom, $"selection {changed} in {bounds}");
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ShortcutGuideSearch_Fits()
        => WpfTestApplication.Run(() =>
        {
            var panel = new ShortcutGuidePanel(new ShortcutRegistry());
            var window = Host(panel, 320, 400);
            try
            {
                panel.SearchBox.Text = "Hg";
                Settle(window);
                Assert.Equal(30, panel.SearchBox.ActualHeight, 1);
                var host = Host(panel.SearchBox);
                Assert.True(host.ViewportHeight >= host.ExtentHeight - 0.5);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void TheTemplate_AddsOnlyTheHorizontalPadding()
    {
        // The base (borderless) style keeps its own template; only the bordered one changed.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "FloatingTools.sln"))) root = root.Parent!;
        var document = XDocument.Load(Path.Combine(root.FullName, "src", "FloatingTools.App", "SharedUi", "Styles", "TextBoxes.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var bordered = document.Root!.Elements().Single(style => (string?)style.Attribute(x + "Key") == BorderedStyle);
        var host = bordered.Descendants().Single(element => (string?)element.Attribute(x + "Name") == "PART_ContentHost");
        Assert.Equal("{TemplateBinding Padding, Converter={x:Static text:HorizontalPaddingConverter.Instance}}", (string?)host.Attribute("Margin"));

        Assert.Equal(new Thickness(7, 0, 9, 0), HorizontalPaddingConverter.Instance.Convert(new Thickness(7, 4, 9, 2), typeof(Thickness), null!, null!));
        Assert.Equal(new Thickness(), HorizontalPaddingConverter.Instance.Convert(null!, typeof(Thickness), null!, null!));
    }

    private static readonly double BorderedInset = 2;

    private static (TextBox Box, Window Window, FrameworkElement Root) Show(string text, FlowDirection flow, double zoom)
    {
        var box = new TextBox { Text = text, Width = 200, FlowDirection = flow };
        box.SetResourceReference(FrameworkElement.StyleProperty, BorderedStyle);
        // Zoom as the panel does it: a layout scale on the content.
        var root = new Border
        {
            Padding = new Thickness(10),
            LayoutTransform = new ScaleTransform(zoom, zoom),
            Child = box
        };
        root.SetResourceReference(Border.BackgroundProperty, "FloatingToolsBrushSurfaceBase");
        var window = Host(root, 300, 120);
        return (box, window, root);
    }

    private static Window Host(FrameworkElement content, double width, double height)
    {
        var window = new Window
        {
            Content = content,
            Width = width,
            Height = height,
            Left = -10000,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        window.Show();
        Settle(window);
        return window;
    }

    private static void Settle(Window window)
    {
        window.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static ScrollViewer Host(TextBox box) => Descendants(box).OfType<ScrollViewer>().First();

    private static Rect Bounds(FrameworkElement root, FrameworkElement element) =>
        element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));

    private static (byte[] Pixels, int Stride, int Width, int Height) Render(FrameworkElement root)
    {
        root.UpdateLayout();
        var width = (int)Math.Ceiling(root.ActualWidth * ScaleOf(root));
        var height = (int)Math.Ceiling(root.ActualHeight * ScaleOf(root));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        bitmap.Render(visual);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);
        return (pixels, stride, width, height);
    }

    private static (byte[] Pixels, int Stride, int Width, int Height) RenderDirect(FrameworkElement root)
    {
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);
        return (pixels, stride, width, height);
    }

    private static double ScaleOf(FrameworkElement root) => root.LayoutTransform is ScaleTransform scale ? scale.ScaleX : 1;

    /// <summary>The rows (inside the border) that hold text ink, in the root's rendered pixels.</summary>
    private static Rect InkRows(FrameworkElement root, FrameworkElement box, double inset)
    {
        var (pixels, stride, width, height) = Render(root);
        var scale = ScaleOf(root);
        var bounds = Bounds(root, box);
        bounds = new Rect(bounds.X * scale, bounds.Y * scale, bounds.Width * scale, bounds.Height * scale);
        var area = Inner(bounds, inset * scale, width, height);
        var background = Pixel(pixels, stride, area.Left + 1, area.Top + 1);
        int top = int.MaxValue, bottom = -1;
        for (var y = area.Top; y <= area.Bottom; y++)
        for (var x = area.Left; x <= area.Right; x++)
        {
            if (Distance(Pixel(pixels, stride, x, y), background) <= 60) continue;
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }

        return bottom < 0 ? Rect.Empty : new Rect(bounds.Left / scale, top / scale, bounds.Width / scale, (bottom - top + 1) / scale);
    }

    /// <summary>The rows that changed between two renders, inside the box's border.</summary>
    private static Rect Difference((byte[] Pixels, int Stride, int Width, int Height) before, (byte[] Pixels, int Stride, int Width, int Height) after, Rect bounds, double inset)
    {
        var area = Inner(bounds, inset, before.Width, before.Height);
        int top = int.MaxValue, bottom = -1;
        for (var y = area.Top; y <= area.Bottom; y++)
        for (var x = area.Left; x <= area.Right; x++)
        {
            if (Distance(Pixel(before.Pixels, before.Stride, x, y), Pixel(after.Pixels, after.Stride, x, y)) <= 20) continue;
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }

        return bottom < 0 ? Rect.Empty : new Rect(bounds.Left, top, bounds.Width, bottom - top + 1);
    }

    private static (int Left, int Top, int Right, int Bottom) Inner(Rect bounds, double inset, int width, int height) =>
        (Math.Max(0, (int)Math.Ceiling(bounds.Left + inset)),
         Math.Max(0, (int)Math.Ceiling(bounds.Top + inset)),
         Math.Min(width - 1, (int)Math.Floor(bounds.Right - inset) - 1),
         Math.Min(height - 1, (int)Math.Floor(bounds.Bottom - inset) - 1));

    private static (byte B, byte G, byte R) Pixel(byte[] pixels, int stride, int x, int y)
    {
        var index = (y * stride) + (x * 4);
        return (pixels[index], pixels[index + 1], pixels[index + 2]);
    }

    private static int Distance((byte B, byte G, byte R) a, (byte B, byte G, byte R) b) =>
        Math.Abs(a.B - b.B) + Math.Abs(a.G - b.G) + Math.Abs(a.R - b.R);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
