using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services.NotePdf;
using System.IO;
using SkiaSharp;

namespace FloatingTools.Tests.Services.Pdf;

/// <summary>A page as gray levels (255 = white paper).</summary>
internal sealed class GrayPage(int width, int height, byte[] pixels)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;

    /// <summary>Ink (0..1) of every block x block square: the picture with antialiasing and hinting differences averaged out.</summary>
    public double[] Coverage(int block)
    {
        var columns = (Width + block - 1) / block;
        var rows = (Height + block - 1) / block;
        var coverage = new double[columns * rows];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
            coverage[y / block * columns + x / block] += 255 - Pixels[y * Width + x];
        for (var index = 0; index < coverage.Length; index++) coverage[index] /= 255d * block * block;
        return coverage;
    }
}

internal readonly record struct PageComparison(double MeanBlockDifference, double WorstBlockDifference, double InkRatio, double DifferentBlocks);

internal static class PdfRaster
{
    public const int Width = 794;
    public const int Height = 1123;
    public const int Block = 8;

    private const string RendererScript = "RenderPdf.ps1";
    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// The pages of a PDF as Windows renders them (Windows.Data.Pdf), Width pixels wide. The rendering runs in a
    /// Windows PowerShell process of its own (RenderPdf.ps1), which is stopped as soon as the pages are written:
    /// a process that has used Windows.Data.Pdf can keep spinning at 100% CPU while it exits, and that must not
    /// be the test host (a spinning test host outlives the test run and locks the test assembly).
    /// </summary>
    public static IReadOnlyList<GrayPage> RenderPdf(byte[] pdf)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"FloatingTools-pdf-render-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var input = Path.Combine(folder, "input.pdf");
            File.WriteAllBytes(input, pdf);
            var pageCount = RunRenderer(input, folder);
            var pages = new List<GrayPage>();
            for (var index = 0; index < pageCount; index++) pages.Add(FromPng(File.ReadAllBytes(Path.Combine(folder, $"page-{index}.png"))));
            return pages;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
                // The renderer was stopped a moment ago and can still hold a file: the temp folder is left behind.
            }
        }
    }

    private static int RunRenderer(string pdf, string folder)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "Services", "Pdf", RendererScript);
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new System.Diagnostics.ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Pdf", pdf, "-OutDir", folder, "-Width", Width.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(argument);

        using var renderer = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("The PDF renderer did not start.");
        var errors = new System.Text.StringBuilder();
        renderer.OutputDataReceived += (_, _) => { };
        renderer.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) lock (errors) errors.AppendLine(e.Data);
        };
        renderer.BeginOutputReadLine();
        renderer.BeginErrorReadLine();

        var done = Path.Combine(folder, "done.txt");
        var deadline = DateTime.UtcNow + RenderTimeout;
        while (!File.Exists(done) && !renderer.HasExited && DateTime.UtcNow < deadline) Thread.Sleep(25);

        var finished = File.Exists(done);
        if (!renderer.HasExited)
        {
            renderer.Kill(true);
            renderer.WaitForExit(10_000);
        }

        if (!finished)
            throw new InvalidOperationException($"Windows.Data.Pdf did not render the PDF (exit {(renderer.HasExited ? renderer.ExitCode : -1)}). {errors}");
        return int.Parse(File.ReadAllText(done).Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // Windows renders at the display's scaling (125% gives 993 pixels for a requested 794), so the
    // picture is resampled to the reference size: the page has the same extent in both.
    private static GrayPage FromPng(byte[] png)
    {
        using var decoded = SKBitmap.Decode(png);
        using var scaled = decoded.Width == Width && decoded.Height == Height
            ? decoded.Copy()
            : decoded.Resize(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var gray = new byte[Width * Height];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var pixel = scaled.GetPixel(x, y);
            var alpha = pixel.Alpha / 255d;
            var value = (0.299 * pixel.Red + 0.587 * pixel.Green + 0.114 * pixel.Blue) * alpha + 255 * (1 - alpha);
            gray[y * Width + x] = (byte)Math.Round(value);
        }

        return new GrayPage(Width, Height, gray);
    }

    /// <summary>The pages WPF itself draws for the note's export document: what the PDF is meant to look like.</summary>
    public static IReadOnlyList<GrayPage> RenderReference(NoteDocument note, NoteTextDefaults defaults)
    {
        var pages = new List<GrayPage>();
        PdfTestSupport.OnSta(() =>
        {
            using var source = NotePdfDocumentBuilder.Build(note, defaults);
            var paginator = ((IDocumentPaginatorSource)source.Document).DocumentPaginator;
            paginator.PageSize = new Size(NotePdfLayout.PageWidthDips, NotePdfLayout.PageHeightDips);
            for (var index = 0; ; index++)
            {
                using var page = paginator.GetPage(index);
                if (page == DocumentPage.Missing) break;
                var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
                var paper = new DrawingVisual();
                using (var context = paper.RenderOpen()) context.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
                bitmap.Render(paper);
                bitmap.Render(page.Visual);
                var stride = Width * 4;
                var pixels = new byte[stride * Height];
                bitmap.CopyPixels(pixels, stride, 0);
                var gray = new byte[Width * Height];
                for (var offset = 0; offset < gray.Length; offset++)
                    gray[offset] = (byte)Math.Round(0.299 * pixels[offset * 4 + 2] + 0.587 * pixels[offset * 4 + 1] + 0.114 * pixels[offset * 4]);
                pages.Add(new GrayPage(Width, Height, gray));
            }
        }, TimeSpan.FromSeconds(120));
        return pages;
    }

    /// <summary>For looking at a mismatch: reference, PDF and their difference side by side (written when FLOATINGTOOLS_PDF_DIAGNOSTICS names a folder).</summary>
    public static void SaveDiagnostic(string name, GrayPage reference, GrayPage actual)
    {
        var folder = Environment.GetEnvironmentVariable("FLOATINGTOOLS_PDF_DIAGNOSTICS");
        if (string.IsNullOrEmpty(folder)) return;
        System.IO.Directory.CreateDirectory(folder);
        using var bitmap = new SKBitmap(reference.Width * 3, reference.Height);
        for (var y = 0; y < reference.Height; y++)
        for (var x = 0; x < reference.Width; x++)
        {
            var expected = reference.Pixels[y * reference.Width + x];
            var found = actual.Pixels[y * reference.Width + x];
            bitmap.SetPixel(x, y, new SKColor(expected, expected, expected));
            bitmap.SetPixel(reference.Width + x, y, new SKColor(found, found, found));
            var difference = (byte)Math.Min(255, Math.Abs(expected - found) * 2);
            bitmap.SetPixel(reference.Width * 2 + x, y, new SKColor(255, (byte)(255 - difference), (byte)(255 - difference)));
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, name + ".png"), data.ToArray());
    }

    public static PageComparison Compare(GrayPage reference, GrayPage actual)
    {
        var expected = reference.Coverage(Block);
        var found = actual.Coverage(Block);
        double total = 0, worst = 0, expectedInk = 0, foundInk = 0;
        var different = 0;
        for (var index = 0; index < expected.Length; index++)
        {
            var difference = Math.Abs(expected[index] - found[index]);
            total += difference;
            worst = Math.Max(worst, difference);
            expectedInk += expected[index];
            foundInk += found[index];
            if (difference > 0.3) different++;
        }

        return new PageComparison(total / expected.Length, worst, expectedInk == 0 ? 1 : foundInk / expectedInk, (double)different / expected.Length);
    }
}
