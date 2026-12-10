using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FloatingTools.Tests;

/// <summary>Small synthetic images for tests (real, decodable PNG and JPEG files; no user content).</summary>
internal static class TestImages
{
    public static byte[] Png(int width, int height, byte seed) => Encode(new PngBitmapEncoder(), width, height, seed);

    public static byte[] Jpeg(int width, int height, byte seed) => Encode(new JpegBitmapEncoder { QualityLevel = 80 }, width, height, seed);

    /// <summary>The size in pixels of an encoded image.</summary>
    public static (int Width, int Height) Size(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    private static byte[] Encode(BitmapEncoder encoder, int width, int height, byte seed)
    {
        var stride = width * 3;
        var pixels = new byte[stride * height];
        for (var index = 0; index < pixels.Length; index++) pixels[index] = (byte)(seed + index % 251);
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
