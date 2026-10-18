using System.Windows;
using SkiaSharp;

namespace FloatingTools.App.Services.NotePdf;

/// <summary>
/// An image block in the export document: WPF only needs its size to lay it out (and keep it
/// whole on a page); the PDF writer draws the image's source bytes at that place.
/// </summary>
internal sealed class NotePdfImageElement : FrameworkElement
{
    public NotePdfImageElement(SKImage image, double width, double height)
    {
        Image = image;
        Width = width;
        Height = height;
        HorizontalAlignment = HorizontalAlignment.Center;
        FlowDirection = FlowDirection.LeftToRight;
    }

    public SKImage Image { get; }
}
