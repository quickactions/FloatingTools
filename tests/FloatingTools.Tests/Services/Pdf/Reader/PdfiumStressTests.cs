using System.Diagnostics;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Services.Pdf.Reader;

/// <summary>
/// N10 stress and lifetime: repeated open/close, hundreds of renders, failures, cancellation and
/// disposal under load, engine shutdown with documents open. Leaks are looked for in native
/// memory (private bytes) and OS handles, after the managed heap is collected. Runs in the PDF
/// engine collection, never alongside timing-sensitive UI tests.
/// </summary>
[Collection(PdfEngineCollection.Name)]
public sealed class PdfiumStressTests(ITestOutputHelper output) : IDisposable
{
    private readonly PdfTempFolder _files = new();

    public void Dispose() => _files.Dispose();

    private static T Run<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();

    private static (long PrivateBytes, int Handles) Footprint()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return (process.PrivateMemorySize64, process.HandleCount);
    }

    [Fact]
    public void OpeningAndClosing300Times_LeaksNoHandlesOrNativeMemory()
    {
        var path = _files.Write("doc.pdf", PdfFixtures.NumberedPages(5));
        var corrupt = _files.Write("bad.pdf", PdfFixtures.Corrupt());
        using var engine = new PdfiumEngine();
        void Cycle(int times)
        {
            for (var i = 0; i < times; i++)
            {
                using (var session = Run(engine.OpenAsync(path)))
                {
                    Run(session.RenderAsync(new PdfRenderRequest(i % 5, 0.5)));
                    Run(session.GetPageTextAsync(i % 5));
                    session.DisposeAsync().AsTask().Wait();
                }

                Assert.Throws<PdfOpenException>(() => Run(engine.OpenAsync(corrupt)));
            }
        }

        Cycle(30); // warm up caches, fonts, the thread
        var before = Footprint();
        Cycle(300);
        var after = Footprint();
        output.WriteLine($"private bytes {before.PrivateBytes / 1048576.0:0.0} → {after.PrivateBytes / 1048576.0:0.0} MB, handles {before.Handles} → {after.Handles}");
        Assert.Equal(0, engine.OpenSessionCount);
        Assert.True(after.Handles - before.Handles < 30, $"handles grew by {after.Handles - before.Handles}");
        Assert.True(after.PrivateBytes - before.PrivateBytes < 40L * 1024 * 1024, $"private bytes grew by {(after.PrivateBytes - before.PrivateBytes) / 1048576.0:0.0} MB");
    }

    [Fact]
    public void Rendering150Pages_KeepsMemoryFlat_AndEveryBitmapIsRight()
    {
        var path = _files.Write("long.pdf", PdfFixtures.NumberedPages(150));
        using var engine = new PdfiumEngine();
        using var session = Run(engine.OpenAsync(path));
        for (var page = 0; page < 20; page++) Run(session.RenderAsync(new PdfRenderRequest(page, 2)));
        var before = Footprint();
        var watch = Stopwatch.StartNew();
        for (var page = 0; page < 150; page++)
        {
            var result = Run(session.RenderAsync(new PdfRenderRequest(page, 2)));
            Assert.Equal((1224, 1584), (result.Bitmap.PixelWidth, result.Bitmap.PixelHeight));
            Assert.Equal(page, result.PageIndex);
        }

        watch.Stop();
        var after = Footprint();
        output.WriteLine($"150 renders at 1224×1584 in {watch.ElapsedMilliseconds} ms ({watch.ElapsedMilliseconds / 150.0:0.0} ms each); private bytes {before.PrivateBytes / 1048576.0:0.0} → {after.PrivateBytes / 1048576.0:0.0} MB");
        Assert.True(after.PrivateBytes - before.PrivateBytes < 64L * 1024 * 1024, "bitmaps no one holds must be released");
    }

    [Fact]
    public void CancellingAndDisposingUnderLoad_NeverCrashes_NorLeavesWork()
    {
        var path = _files.Write("busy.pdf", PdfFixtures.Pages([.. Enumerable.Range(0, 12).Select(_ => new FixturePage(Rectangles: 20_000))]));
        using var engine = new PdfiumEngine();
        for (var round = 0; round < 15; round++)
        {
            var session = Run(engine.OpenAsync(path));
            using var cancel = new CancellationTokenSource();
            var tasks = Enumerable.Range(0, 12).Select(page => session.RenderAsync(new PdfRenderRequest(page, 1.5), cancel.Token)).ToList();
            Thread.Sleep(round * 3);
            if (round % 2 == 0) cancel.Cancel();
            session.Dispose(); // with renders still queued or running
            Task.WaitAll([.. tasks.Select(task => task.ContinueWith(_ => { }))], TimeSpan.FromSeconds(30));
            Assert.All(tasks, task => Assert.True(task.IsCompleted));
            Assert.All(tasks.Where(task => task.IsFaulted), task => Assert.IsType<ObjectDisposedException>(task.Exception!.InnerException));
        }

        Assert.Equal(0, engine.OpenSessionCount);
        using var fresh = Run(engine.OpenAsync(path));
        Assert.Equal(12, fresh.PageCount);
    }

    [Fact]
    public void ShuttingDownWithDocumentsOpenAndRendering_ClosesEverything()
    {
        var path = _files.Write("doc.pdf", PdfFixtures.NumberedPages(40));
        var engine = new PdfiumEngine();
        var sessions = Enumerable.Range(0, 5).Select(_ => Run(engine.OpenAsync(path))).ToList();
        var pending = sessions.SelectMany(session => Enumerable.Range(0, 40).Select(page => session.RenderAsync(new PdfRenderRequest(page, 1)))).ToList();
        var watch = Stopwatch.StartNew();
        engine.Dispose();
        watch.Stop();
        output.WriteLine($"shutdown with 5 documents and {pending.Count} queued renders: {watch.ElapsedMilliseconds} ms");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.All(sessions, session => Assert.True(session.IsDisposed));
        Task.WaitAll([.. pending.Select(task => task.ContinueWith(_ => { }))], TimeSpan.FromSeconds(10));
        Assert.All(pending, task => Assert.True(task.IsCompleted));
        using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None)) { }
    }

    [Fact]
    public void MaliciousRequests_AreRefusedWithoutTouchingPdfium()
    {
        var path = _files.Write("doc.pdf", PdfFixtures.Pages(new FixturePage(14400, 14400)));
        using var engine = new PdfiumEngine();
        using var session = Run(engine.OpenAsync(path));
        var refused = 0;
        foreach (var request in new[]
                 {
                     new PdfRenderRequest(0, double.NaN), new PdfRenderRequest(0, double.MaxValue), new PdfRenderRequest(0, -0.0),
                     new PdfRenderRequest(0, 1e-300), new PdfRenderRequest(0, 5), new PdfRenderRequest(-7, 1), new PdfRenderRequest(int.MinValue, 1),
                     new PdfRenderRequest(0, 1, new PdfPixelRect(int.MaxValue, 0, 1, 1)), new PdfRenderRequest(0, 1, new PdfPixelRect(0, 0, int.MaxValue, int.MaxValue)),
                     new PdfRenderRequest(0, 1, new PdfPixelRect(10, 10, -5, 5))
                 })
        {
            try
            {
                Run(session.RenderAsync(request));
            }
            catch (ArgumentOutOfRangeException)
            {
                refused++;
            }
        }

        Assert.Equal(10 - 1, refused); // 1e-300 is a legal (tiny) scale: one-pixel page
    }
}
