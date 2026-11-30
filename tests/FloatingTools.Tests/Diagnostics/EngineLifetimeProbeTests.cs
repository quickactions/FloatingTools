using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.Tests.Services.Pdf.Reader;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Diagnostics;

/// <summary>
/// OCR and PDFium engine measurements (opt-in: FLOATINGTOOLS_ENGINE_PROBE=1, run alone in its
/// own test host; FLOATINGTOOLS_ENGINE_PROBE_OUT names a file for the tables). Deterministic
/// rendered fixtures, the real RapidOCR models and the real PDFium library: stage timings,
/// configurations compared interleaved (so machine noise falls on all of them alike), the
/// memory an idle release gives back and what loading again costs. The full collections are
/// the measurement's (<see cref="NotesMemoryProbeTests.Counters"/>), never the product's.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class EngineLifetimeProbeTests(ITestOutputHelper output)
{
    private const int Rounds = 7;

    private static bool Enabled => Environment.GetEnvironmentVariable("FLOATINGTOOLS_ENGINE_PROBE") == "1";

    /// <summary>What each fixture says; the recognized text must match it (case and spacing aside).</summary>
    private static readonly (string Name, string Text, int Width)[] Fixtures =
    [
        ("sentence", "The quick brown fox jumps over the lazy dog 123", 760),
        ("symbols", "P(A|B) = 0.25, x^2 + y_1 <= 10%, 37.5°C, $40 -> €35", 760),
        ("path", @"C:\Users\dev\project\src\main_v2.cs", 620),
        ("paragraph", "Release notes: the reader opens large documents faster.\nSearch now keeps its place between pages.", 900)
    ];

    [Fact]
    public void MeasureOcr() => WpfTestApplication.Run(() =>
    {
        if (!Enabled) { output.WriteLine("Skipped: set FLOATINGTOOLS_ENGINE_PROBE=1."); return; }
        var models = Path.Combine(AppContext.BaseDirectory, "models", "v5");
        Assert.True(Directory.Exists(models), "The OCR models are not next to the test assembly.");
        var report = new StringBuilder();
        var images = Fixtures.Select(fixture => (fixture.Name, fixture.Text, Bytes: Render(fixture.Text, fixture.Width))).ToArray();

        // 1. Configurations, interleaved round by round, each warmed first.
        RapidOcrEngineOptions[] configurations =
        [
            RapidOcrEngineOptions.Default,
            RapidOcrEngineOptions.Default with { IntraOpThreads = 1, RecognitionParallelism = 1 },
            RapidOcrEngineOptions.Default with { IntraOpThreads = Math.Max(1, Environment.ProcessorCount / 2), RecognitionParallelism = 2 }
        ];
        var services = configurations.Select(options => new RapidOcrLocalOcrService(models, options with { IdleRelease = TimeSpan.FromHours(1) })).ToArray();
        try
        {
            var totals = configurations.Select(_ => new List<double>()).ToArray();
            var stages = configurations.Select(_ => new List<OcrRecognitionTimings>()).ToArray();
            var correct = new int[configurations.Length];
            foreach (var service in services) foreach (var image in images) Recognize(service, image.Bytes);
            for (var round = 0; round < Rounds; round++)
            {
                for (var index = 0; index < services.Length; index++)
                {
                    foreach (var image in images)
                    {
                        var watch = Stopwatch.StartNew();
                        var result = Recognize(services[index], image.Bytes);
                        totals[index].Add(watch.Elapsed.TotalMilliseconds);
                        stages[index].Add(result.Timings);
                        if (Same(result.Text, image.Text)) correct[index]++;
                    }
                }
            }

            report.AppendLine($"OCR configurations ({Environment.ProcessorCount} logical processors; {Rounds} rounds x {images.Length} fixtures; median ms per fixture)");
            report.AppendLine("| threads | rec. parallelism | total | detection | classification | recognition | exact fixtures |");
            report.AppendLine("|---:|---:|---:|---:|---:|---:|---:|");
            for (var index = 0; index < configurations.Length; index++)
            {
                report.AppendLine($"| {configurations[index].IntraOpThreads} | {configurations[index].RecognitionParallelism} | {Median(totals[index]):0.0} | "
                    + $"{Median(stages[index].Select(t => t.DetectionMilliseconds)):0.0} | {Median(stages[index].Select(t => t.ClassificationMilliseconds)):0.0} | "
                    + $"{Median(stages[index].Select(t => t.RecognitionMilliseconds)):0.0} | {correct[index]}/{Rounds * images.Length} |");
            }

            report.AppendLine();
            report.AppendLine("Recognized text (default configuration):");
            foreach (var image in images)
                report.AppendLine($"- {image.Name}: {(Same(Recognize(services[0], image.Bytes).Text, image.Text) ? "exact" : "DIFFERS")}: `{Recognize(services[0], image.Bytes).Text.Replace("\n", " \\n ")}`");
        }
        finally
        {
            foreach (var service in services) service.Dispose();
        }

        // 2. Lifetime: load, steady use, idle release, reload, repeated cycles.
        report.AppendLine();
        report.AppendLine("OCR engine lifetime (default configuration)");
        report.AppendLine("| phase | private bytes MB | working set MB | managed MB | ms |");
        report.AppendLine("|---|---:|---:|---:|---:|");
        void Row(string phase, double milliseconds = double.NaN)
        {
            var counters = NotesMemoryProbeTests.Counters.Read();
            report.AppendLine($"| {phase} | {counters.PrivateBytes / 1048576.0:0.0} | {counters.WorkingSet / 1048576.0:0.0} | {counters.Managed / 1048576.0:0.0} | {(double.IsNaN(milliseconds) ? "" : milliseconds.ToString("0"))} |");
        }

        using (var ocr = new RapidOcrLocalOcrService(models, RapidOcrEngineOptions.Default with { IdleRelease = TimeSpan.FromHours(1) }))
        {
            Row("before first use");
            var watch = Stopwatch.StartNew();
            Recognize(ocr, images[0].Bytes);
            Row("first recognition (loads the models)", watch.Elapsed.TotalMilliseconds);
            for (var run = 0; run < 20; run++) Recognize(ocr, images[run % images.Length].Bytes);
            Row("after 20 more recognitions");
            Assert.True(ocr.TryReleaseIdleEngine());
            Row("after idle release");
            watch.Restart();
            Recognize(ocr, images[0].Bytes);
            Row("first recognition after release (reload)", watch.Elapsed.TotalMilliseconds);
            for (var cycle = 0; cycle < 5; cycle++)
            {
                Assert.True(ocr.TryReleaseIdleEngine());
                Recognize(ocr, images[cycle % images.Length].Bytes);
            }

            Assert.True(ocr.TryReleaseIdleEngine());
            Row("after 5 more release/reload cycles, released");
            Assert.Equal(7, ocr.LoadCount);
        }

        Write(report);
    }, TimeSpan.FromMinutes(15));

    [Fact]
    public void MeasurePdfium()
    {
        if (!Enabled) { output.WriteLine("Skipped: set FLOATINGTOOLS_ENGINE_PROBE=1."); return; }
        var report = new StringBuilder();
        report.AppendLine("PDFium library lifetime (20-page synthetic document, every page rendered at 1.5x)");
        report.AppendLine("| phase | private bytes MB | working set MB | ms |");
        report.AppendLine("|---|---:|---:|---:|");
        void Row(string phase, double milliseconds = double.NaN)
        {
            var counters = NotesMemoryProbeTests.Counters.Read();
            report.AppendLine($"| {phase} | {counters.PrivateBytes / 1048576.0:0.0} | {counters.WorkingSet / 1048576.0:0.0} | {(double.IsNaN(milliseconds) ? "" : milliseconds.ToString("0"))} |");
        }

        using var files = new PdfTempFolder();
        var path = files.Write("probe.pdf", PdfFixtures.Pages([.. Enumerable.Range(1, 20).Select(page =>
            new FixturePage(Lines: [.. Enumerable.Range(1, 30).Select(line => $"Page {page} line {line}: measured text for the probe.")]))]));
        using var engine = new PdfiumEngine(TimeSpan.FromHours(1));
        Row("before first use");

        double OpenRenderClose()
        {
            var watch = Stopwatch.StartNew();
            var session = Run(engine.OpenAsync(path));
            var first = watch.Elapsed.TotalMilliseconds;
            for (var page = 0; page < 20; page++)
                _ = Run(session.RenderAsync(new PdfRenderRequest(page, 1.5)));
            session.Dispose();
            return first;
        }

        Row("open (library init) + first open", OpenRenderClose());
        Row("document closed, library kept");
        var warm = Enumerable.Range(0, 5).Select(_ => OpenRenderClose()).ToArray();
        Row("5 more warm open/render/close", Median(warm));
        Assert.True(Run(engine.TryReleaseIdleLibraryAsync()));
        Row("after idle release");
        Row("open after release (library init again)", OpenRenderClose());
        for (var cycle = 0; cycle < 10; cycle++)
        {
            Assert.True(Run(engine.TryReleaseIdleLibraryAsync()));
            OpenRenderClose();
        }

        Assert.True(Run(engine.TryReleaseIdleLibraryAsync()));
        Row("after 10 more release/reinit cycles, released");
        Write(report);
    }

    private static OcrRecognition Recognize(RapidOcrLocalOcrService service, byte[] bytes)
    {
        using var image = new CapturedScreenImage([.. bytes]); // disposing an image clears its buffer
        return Run(service.RecognizeAsync(image));
    }

    private static T Run<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromMinutes(2)).GetAwaiter().GetResult();

    private static bool Same(string recognized, string expected) =>
        string.Equals(Squash(recognized), Squash(expected), StringComparison.OrdinalIgnoreCase);

    private static string Squash(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }

    private void Write(StringBuilder report)
    {
        output.WriteLine(report.ToString());
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_ENGINE_PROBE_OUT") is { Length: > 0 } file)
            File.AppendAllText(file, report + Environment.NewLine);
    }

    /// <summary>Black text on white at 96 DPI, like a screen capture of a light page.</summary>
    private static byte[] Render(string text, int width)
    {
        var lines = text.Split('\n');
        var height = 40 + lines.Length * 44;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            for (var index = 0; index < lines.Length; index++)
            {
                var formatted = new FormattedText(lines[index], System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Black, 1);
                context.DrawText(formatted, new Point(16, 20 + index * 44));
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new BmpBitmapEncoder(); // what the screen capture produces
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
