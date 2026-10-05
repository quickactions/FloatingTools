using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FloatingTools.Tests.SharedUi.Direction;

public enum InkSide
{
    None,
    Left,
    Right
}

/// <summary>
/// Finds the physical side text occupies inside an element. The element is rendered
/// through an ancestor, because WPF applies an RTL mirror where an element's direction
/// differs from its parent's and rendering the element alone would hide it. Ink is any
/// pixel that differs clearly from the element's dominant background, so the probe
/// works in either theme.
/// </summary>
internal static class TextInkProbe
{
    private const int Inset = 3;
    private const int InkDistance = 60;

    public static InkSide Side(FrameworkElement root, FrameworkElement element) =>
        Measure(root, element).Side;

    public static (InkSide Side, Rect InkBounds) Measure(
        FrameworkElement root, FrameworkElement element)
    {
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);

        var bounds = element.TransformToAncestor(root)
            .TransformBounds(new Rect(element.RenderSize));
        var left = Math.Max(0, (int)Math.Ceiling(bounds.Left) + Inset);
        var right = Math.Min(width - 1, (int)Math.Floor(bounds.Right) - Inset);
        var top = Math.Max(0, (int)Math.Ceiling(bounds.Top) + Inset);
        var bottom = Math.Min(height - 1, (int)Math.Floor(bounds.Bottom) - Inset);

        var background = DominantColor(pixels, stride, left, right, top, bottom);
        int inkLeft = int.MaxValue, inkRight = -1;
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                if (Distance(pixels, stride, x, y, background) > InkDistance)
                {
                    inkLeft = Math.Min(inkLeft, x);
                    inkRight = Math.Max(inkRight, x);
                }
            }
        }

        if (inkRight < 0)
        {
            return (InkSide.None, Rect.Empty);
        }

        var side = inkLeft - left < right - inkRight ? InkSide.Left : InkSide.Right;
        return (side, new Rect(inkLeft, top, inkRight - inkLeft + 1, bottom - top + 1));
    }

    private static (byte B, byte G, byte R) DominantColor(
        byte[] pixels, int stride, int left, int right, int top, int bottom)
    {
        var counts = new Dictionary<int, int>();
        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                var offset = y * stride + x * 4;
                var key = (pixels[offset] << 16) | (pixels[offset + 1] << 8) | pixels[offset + 2];
                counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
            }
        }

        var dominant = counts.MaxBy(pair => pair.Value).Key;
        return ((byte)(dominant >> 16), (byte)(dominant >> 8), (byte)dominant);
    }

    private static int Distance(
        byte[] pixels, int stride, int x, int y, (byte B, byte G, byte R) color)
    {
        var offset = y * stride + x * 4;
        return Math.Abs(pixels[offset] - color.B)
            + Math.Abs(pixels[offset + 1] - color.G)
            + Math.Abs(pixels[offset + 2] - color.R);
    }
}
