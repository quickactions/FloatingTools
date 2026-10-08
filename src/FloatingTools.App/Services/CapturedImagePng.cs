using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace FloatingTools.App.Services;

/// <summary>Lossless PNG bytes for a captured screen image (Notes stores images as PNG).</summary>
public static class CapturedImagePng
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Encode(ReadOnlyMemory<byte> imageData)
    {
        if (imageData.Span.StartsWith(PngSignature))
        {
            return imageData.ToArray();
        }

        using var source = MemoryMarshal.TryGetArray(imageData, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(imageData.ToArray(), writable: false);
        var frame = BitmapDecoder.Create(
            source,
            BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad).Frames[0];
        if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0)
        {
            throw new InvalidDataException("The captured image has no pixels.");
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(frame);
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
