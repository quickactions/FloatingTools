using System.Diagnostics;
using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Pdf;
using FloatingTools.Tests.Services.Pdf.Reader;
using SkiaSharp;
using Xunit.Abstractions;
using static FloatingTools.Tests.Views.PdfReader.PdfReaderHarness;

namespace FloatingTools.Tests.Views.PdfReader;

/// <summary>
/// Measured scenarios for the reader (N10–N13). Opt-in (FLOATINGTOOLS_PDF_PERF=1) so the
/// regular suites stay fast and timing-sensitive tests never share the machine with them; the
/// bounds are generous regression guards, the printed numbers are the report.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class PdfReaderPerformanceTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("FLOATINGTOOLS_PDF_PERF") == "1";

    private void Report(string line) => output.WriteLine(line);

    private static byte[] FormulaHeavyNotesPdf()
    {
        string[] sources = [@"\frac{a+b}{c-d}", @"\sum_{i=1}^{n} i^2 = \frac{n(n+1)(2n+1)}{6}", @"\int_0^1 x^2\,dx", @"\sqrt{x^2+y^2}", @"P(A\mid B)=\frac{P(B\mid A)P(A)}{P(B)}"];
        var blocks = new List<NoteBlock>();
        for (var index = 0; index < 60; index++)
        {
            blocks.Add(PdfTestSupport.Text($"Formula {index + 1}: inline ${sources[index % sources.Length]}$ and more text."));
            blocks.Add(new FormulaNoteBlock { Source = sources[(index + 2) % sources.Length] });
        }

        return PdfTestSupport.Export(PdfTestSupport.Note("Formulas", [.. blocks])).Content;
    }

    private static byte[] ImageHeavyPdf(string folder)
    {
        // 12 pages, each with a large photo-like image (noise + gradient: poorly compressible).
        using var document = new PdfSharp.Pdf.PdfDocument();
        var random = new Random(3);
        for (var page = 0; page < 12; page++)
        {
            using var bitmap = new SKBitmap(1600, 1200);
            for (var y = 0; y < 1200; y++)
            for (var x = 0; x < 1600; x++)
                bitmap.SetPixel(x, y, new SKColor((byte)(x * 255 / 1600), (byte)(y * 255 / 1200), (byte)random.Next(256)));
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85);
            var path = Path.Combine(folder, $"photo-{page}.jpg");
            File.WriteAllBytes(path, data.ToArray());
            var pdfPage = document.AddPage();
            using var graphics = PdfSharp.Drawing.XGraphics.FromPdfPage(pdfPage);
            using var picture = PdfSharp.Drawing.XImage.FromFile(path);
            graphics.DrawImage(picture, 36, 36, pdfPage.Width.Point - 72, (pdfPage.Width.Point - 72) * 0.75);
        }

        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    [Fact]
    public void Engine_Scenarios()
    {
        if (!Enabled) { Report("Skipped: set FLOATINGTOOLS_PDF_PERF=1."); return; }
        using var files = new PdfTempFolder();
        var one = files.Write("one.pdf", PdfFixtures.NumberedPages(1));
        var twenty = files.Write("twenty.pdf", PdfFixtures.NumberedPages(20, "needle", 4, 17));
        using var engine = new PdfiumEngine();
        T Time<T>(string label, Func<T> action, double limitMs)
        {
            var watch = Stopwatch.StartNew();
            var result = action();
            watch.Stop();
            Report($"{label}: {watch.Elapsed.TotalMilliseconds:0.0} ms");
            Assert.True(watch.Elapsed.TotalMilliseconds < limitMs, $"{label} took {watch.Elapsed.TotalMilliseconds:0} ms (limit {limitMs})");
            return result;
        }

        var first = Time("first PDFium start + 1-page open", () => engine.OpenAsync(one).GetAwaiter().GetResult(), 3000);
        first.Dispose();
        Time("1-page open (warm)", () => { using var s = engine.OpenAsync(one).GetAwaiter().GetResult(); return 0; }, 300);
        using var session = Time("20-page open", () => engine.OpenAsync(twenty).GetAwaiter().GetResult(), 500);
        var fit = PdfReaderLayout.FitWidthZoom(session.Pages, 900);
        Time("first page at fit width (900 DIP, 150 % display)", () => session.RenderAsync(new PdfRenderRequest(0, PdfRenderCache.TargetPixelsPerPoint(fit, 1.5))).GetAwaiter().GetResult(), 500);
        foreach (var dpi in new[] { 96, 150, 200 })
            Time($"one page at {dpi} DPI ({Math.Round(612 * dpi / 72.0)}×{Math.Round(792 * dpi / 72.0)} px)",
                () => session.RenderAsync(new PdfRenderRequest(1, dpi / 72.0)).GetAwaiter().GetResult(), 600);
        Time("zoom 100 % → 200 % → 100 % (one page each, 150 % display)", () =>
        {
            foreach (var zoom in new[] { 1.0, 2.0, 1.0 })
                session.RenderAsync(new PdfRenderRequest(2, PdfRenderCache.TargetPixelsPerPoint(zoom, 1.5))).GetAwaiter().GetResult();
            return 0;
        }, 1500);
        var search = new PdfTextSearch(session);
        var matches = Time("search 20 pages (cold: text read and indexed)", () => search.FindAllAsync("needle").GetAwaiter().GetResult(), 1500);
        Assert.Equal(2, matches.Count);
        Time("search 20 pages (warm)", () => search.FindAllAsync("lazy dog").GetAwaiter().GetResult(), 200);

        var formulas = files.Write("formulas.pdf", FormulaHeavyNotesPdf());
        Report($"formula-heavy Notes PDF: {new FileInfo(formulas).Length / 1024} KB");
        using var formulaSession = Time("formula-heavy Notes PDF open", () => engine.OpenAsync(formulas).GetAwaiter().GetResult(), 1000);
        Time($"formula-heavy: all {formulaSession.PageCount} pages at 150 % display, fit 900 DIP", () =>
        {
            var ppp = PdfRenderCache.TargetPixelsPerPoint(PdfReaderLayout.FitWidthZoom(formulaSession.Pages, 900), 1.5);
            for (var page = 0; page < formulaSession.PageCount; page++) formulaSession.RenderAsync(new PdfRenderRequest(page, ppp)).GetAwaiter().GetResult();
            return 0;
        }, 20_000);

        var images = files.Write("images.pdf", ImageHeavyPdf(files.Root));
        Report($"image-heavy PDF: {new FileInfo(images).Length / 1024} KB, 12 pages");
        using var imageSession = Time("image-heavy PDF open", () => engine.OpenAsync(images).GetAwaiter().GetResult(), 1000);
        Time("image-heavy: all 12 pages at 150 % display, fit 900 DIP", () =>
        {
            var ppp = PdfRenderCache.TargetPixelsPerPoint(PdfReaderLayout.FitWidthZoom(imageSession.Pages, 900), 1.5);
            for (var page = 0; page < 12; page++) imageSession.RenderAsync(new PdfRenderRequest(page, ppp)).GetAwaiter().GetResult();
            return 0;
        }, 20_000);
    }

    [Fact]
    public void Reader_ScrollingAndZooming() => WpfTestApplication.Run(() =>
    {
        if (!Enabled) { Report("Skipped: set FLOATINGTOOLS_PDF_PERF=1."); return; }
        using var h = new PdfReaderHarness(PdfFixtures.NumberedPages(20), width: 900, height: 900);
        var watch = Stopwatch.StartNew();
        var reader = h.Open();
        Report($"Read → first visible pages drawn: {watch.ElapsedMilliseconds} ms (display scale {h.Pages.DpiScale:0.##})");

        var worst = 0L;
        watch.Restart();
        for (var page = 1; page < 20; page++)
        {
            var step = Stopwatch.StartNew();
            h.ScrollToPage(page);
            h.WaitForVisiblePages();
            worst = Math.Max(worst, step.ElapsedMilliseconds);
        }

        Report($"scrolling through 20 pages, page by page: {watch.ElapsedMilliseconds} ms in all, slowest page {worst} ms; cache {h.Pages.Cache!.CachedPageCount} pages, {h.Pages.Cache.CachedBytes / 1048576.0:0.0} MB");
        Assert.True(worst < 1500);

        foreach (var zoom in new[] { 1.0, 2.0, 1.0, 4.0, 0.5 })
        {
            watch.Restart();
            reader.SetZoom(zoom);
            h.Drain();
            h.WaitForVisiblePages();
            var target = PdfRenderCache.TargetPixelsPerPoint(zoom, h.Pages.DpiScale);
            h.WaitUntil(() => h.VisiblePages().All(page => h.Pages.Cache!.Get(page)?.Base is { } b && Math.Abs(b.PixelsPerPoint - h.Pages.Cache.BasePixelsPerPoint(page, target)) < target * 0.03), TimeSpan.FromSeconds(10));
            Report($"zoom to {zoom:P0}: sharp in {watch.ElapsedMilliseconds} ms; cache {h.Pages.Cache!.CachedPageCount} pages, {h.Pages.Cache.CachedBytes / 1048576.0:0.0} MB");
        }

        var search = Stopwatch.StartNew();
        NotePdfReaderViewModel.SearchDelay = TimeSpan.Zero;
        reader.OpenSearch();
        reader.SearchQuery = "lazy dog";
        h.WaitUntil(() => reader.SearchTask is { IsCompleted: true } && !reader.IsSearching);
        Report($"search “lazy dog” in the reader: {search.ElapsedMilliseconds} ms, {reader.Matches.Count} results");
    });
}
