using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.Tests.TestSupport;

namespace FloatingTools.Tests.Services.Pdf.Reader;

/// <summary>
/// The PDFium library's idle release: destroyed after the last document has been closed for a
/// while, initialized again by the next open, and never while a document is open, opening or
/// still closing.
/// </summary>
[Collection(PdfEngineCollection.Name)]
public sealed class PdfiumIdleReleaseTests : IDisposable
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMinutes(1);
    private readonly PdfTempFolder _files = new();
    private readonly ManualTimeProvider _time = new();
    private readonly PdfiumEngine _engine;

    public PdfiumIdleReleaseTests()
    {
        _engine = new PdfiumEngine(IdleDelay, _time);
    }

    public void Dispose()
    {
        _engine.Dispose();
        _files.Dispose();
    }

    private static T Run<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private IPdfDocumentSession Open(string name = "doc.pdf") =>
        Run(_engine.OpenAsync(_files.Write(name, PdfFixtures.Pages(new FixturePage(Lines: ["Idle release"])))));

    // Lets queued PDF-thread work (a close, a release request) run.
    private void Drain() => Run(_engine.TryReleaseIdleLibraryAsync().ContinueWith(static _ => true));

    private void WaitForLibraryState(bool initialized)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (_engine.IsLibraryInitialized != initialized && DateTime.UtcNow < deadline) Thread.Sleep(5);
        Assert.Equal(initialized, _engine.IsLibraryInitialized);
    }

    [Fact]
    public async Task TheLibraryIsReleasedAfterTheLastDocumentClosesAndTheDelayPasses()
    {
        var session = Open();
        Assert.True(_engine.IsLibraryInitialized);
        Assert.False(_engine.IsIdleReleaseScheduled);

        await session.DisposeAsync();
        Assert.True(_engine.IsIdleReleaseScheduled);
        _time.Advance(IdleDelay - TimeSpan.FromSeconds(1));
        Assert.True(_engine.IsLibraryInitialized);

        _time.Advance(TimeSpan.FromSeconds(1));
        WaitForLibraryState(initialized: false);
        Assert.Equal(1, _engine.LibraryLoadCount);
    }

    [Fact]
    public async Task TheNextOpenInitializesTheLibraryAgainAndWorks()
    {
        await Open().DisposeAsync();
        Assert.True(Run(_engine.TryReleaseIdleLibraryAsync()));
        Assert.False(_engine.IsLibraryInitialized);

        await using var session = Open("second.pdf");
        Assert.True(_engine.IsLibraryInitialized);
        Assert.Equal(2, _engine.LibraryLoadCount);
        var text = Run(session.GetPageTextAsync(0));
        Assert.Contains("Idle release", text.Text, StringComparison.Ordinal);
        var render = Run(session.RenderAsync(new PdfRenderRequest(0, 0.5)));
        Assert.True(render.Bitmap.PixelWidth > 0);
    }

    [Fact]
    public async Task AnOpenDocumentKeepsTheLibrary()
    {
        await using var kept = Open("kept.pdf");
        await Open("other.pdf").DisposeAsync();

        // Closing one of two documents never schedules a release, and a forced one is refused.
        Assert.False(_engine.IsIdleReleaseScheduled);
        _time.Advance(IdleDelay * 5);
        Assert.False(Run(_engine.TryReleaseIdleLibraryAsync()));
        Assert.True(_engine.IsLibraryInitialized);
        Assert.Equal(0, Run(kept.GetPageTextAsync(0)).PageIndex);
    }

    [Fact]
    public async Task OpeningCancelsAPendingRelease()
    {
        await Open().DisposeAsync();
        Assert.True(_engine.IsIdleReleaseScheduled);

        await using var session = Open("again.pdf");
        Assert.False(_engine.IsIdleReleaseScheduled);
        _time.Advance(IdleDelay * 2);
        Drain();
        Assert.True(_engine.IsLibraryInitialized);
        Assert.Equal(1, _engine.LibraryLoadCount);
    }

    [Fact]
    public async Task AReleaseQueuedBehindAnOpenNeverPullsTheLibraryFromUnderIt()
    {
        await Open().DisposeAsync();
        // The release and an open race on the PDF thread: whichever runs first, the open's
        // document is usable afterwards.
        var release = _engine.TryReleaseIdleLibraryAsync();
        var open = _engine.OpenAsync(_files.Write("race.pdf", PdfFixtures.Pages(new FixturePage(Lines: ["Race"]))));
        await using var session = Run(open);
        Run(release);

        Assert.True(_engine.IsLibraryInitialized);
        Assert.Contains("Race", Run(session.GetPageTextAsync(0)).Text, StringComparison.Ordinal);
        Assert.False(Run(_engine.TryReleaseIdleLibraryAsync()));
    }

    [Fact]
    public void AFailedOpenSchedulesTheReleaseAgain()
    {
        Assert.Throws<PdfOpenException>(() => Run(_engine.OpenAsync(_files.Write("bad.pdf", PdfFixtures.Corrupt()))));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!_engine.IsIdleReleaseScheduled && DateTime.UtcNow < deadline) Thread.Sleep(5);
        Assert.True(_engine.IsIdleReleaseScheduled);
        _time.Advance(IdleDelay);
        WaitForLibraryState(initialized: false);
    }

    [Fact]
    public async Task RepeatedReleaseAndReinitializationCyclesStayCorrect()
    {
        for (var cycle = 0; cycle < 10; cycle++)
        {
            await using (var session = Open($"cycle{cycle}.pdf"))
            {
                Assert.Contains("Idle release", Run(session.GetPageTextAsync(0)).Text, StringComparison.Ordinal);
                Run(session.RenderAsync(new PdfRenderRequest(0, 1)));
            }

            Assert.True(Run(_engine.TryReleaseIdleLibraryAsync()));
        }

        Assert.Equal(10, _engine.LibraryLoadCount);
        Assert.False(_engine.IsLibraryInitialized);
    }

    [Fact]
    public async Task DisposingTheEngineAfterAReleaseIsClean()
    {
        await Open().DisposeAsync();
        Assert.True(Run(_engine.TryReleaseIdleLibraryAsync()));

        _engine.Dispose();

        Assert.Equal(0, _time.ActiveTimers);
        Assert.False(Run(_engine.TryReleaseIdleLibraryAsync()));
        var late = _files.Write("late.pdf", PdfFixtures.Pages(new FixturePage()));
        Assert.Throws<ObjectDisposedException>(() => { _ = _engine.OpenAsync(late); });
    }
}
