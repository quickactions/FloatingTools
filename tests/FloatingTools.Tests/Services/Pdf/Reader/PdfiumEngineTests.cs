using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Services.Pdf;
using FloatingTools.App.Services.Pdf.Pdfium;

namespace FloatingTools.Tests.Services.Pdf.Reader;

/// <summary>The engine runs its own PDFium thread; these tests never share it with timing-sensitive UI tests.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PdfEngineCollection
{
    public const string Name = "PDF engine";
}

/// <summary>N10: the PDFium engine — loading, errors, pages, rotation, rendering, text, cancellation, lifetime, sharing.</summary>
[Collection(PdfEngineCollection.Name)]
public sealed class PdfiumEngineTests : IDisposable
{
    private readonly PdfTempFolder _files = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose()
    {
        _engine.Dispose();
        _files.Dispose();
    }

    private static T Run<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    // The engine checks requests before queuing them: refusals throw synchronously.
    private static void Refused<T>(Func<Task> call) where T : Exception
    {
        try
        {
            call();
        }
        catch (T)
        {
            return;
        }

        Assert.Fail($"expected {typeof(T).Name}");
    }

    private IPdfDocumentSession Open(byte[] bytes, string name = "doc.pdf") => Run(_engine.OpenAsync(_files.Write(name, bytes)));

    private PdfOpenError OpenError(byte[]? bytes, string name = "doc.pdf")
    {
        var path = bytes is null ? Path.Combine(_files.Root, name) : _files.Write(name, bytes);
        var error = Assert.Throws<PdfOpenException>(() => Run(_engine.OpenAsync(path)));
        return error.Error;
    }

    // ------------------------------------------------------------------ loading

    [Fact]
    public void NothingNativeStarts_UntilTheFirstOpen()
    {
        Assert.False(_engine.IsStarted);
        using var session = Open(PdfFixtures.Pages(new FixturePage()));
        Assert.True(_engine.IsStarted);
        Assert.Equal(1, _engine.OpenSessionCount);
    }

    [Fact]
    public void PagesHaveTheirSizesInPoints_InDocumentOrder()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792), new FixturePage(842, 595), new FixturePage(300, 500)));
        Assert.Equal(3, session.PageCount);
        Assert.Equal([new PdfPageInfo(0, 612, 792), new PdfPageInfo(1, 842, 595), new PdfPageInfo(2, 300, 500)], session.Pages);
    }

    [Theory]
    [InlineData(0, 612, 792)]
    [InlineData(90, 792, 612)]
    [InlineData(180, 612, 792)]
    [InlineData(270, 792, 612)]
    public void ARotatedPage_ReportsItsRotation_AndItsDisplayedSize(int rotate, double width, double height)
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792, rotate, ["Rotated text"])));
        Assert.Equal(rotate, Run(session.GetPageRotationAsync(0)));
        Assert.Equal((width, height), (session.Pages[0].WidthPoints, session.Pages[0].HeightPoints));

        var render = Run(session.RenderAsync(new PdfRenderRequest(0, 0.5)));
        Assert.Equal((306, 396), rotate is 90 or 270 ? (render.FullHeight, render.FullWidth) : (render.FullWidth, render.FullHeight));
    }

    [Fact]
    public void TextOnARotatedPage_HitTestsWhereItsBoundsAre()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792, 90, ["Rotated text"])));
        var bounds = Run(session.GetTextBoundsAsync(0, 0, 1));
        var first = Assert.Single(bounds);
        Assert.True(first.Width < first.Height, $"a rotated letter is taller than wide on screen: {first}");
        var centre = new Point(first.X + first.Width / 2, first.Y + first.Height / 2);
        Assert.Equal(0, Run(session.HitTestCharacterAsync(0, centre, 1)));
    }

    // ------------------------------------------------------------------ errors

    [Fact]
    public void AMissingFile_IsMissing() => Assert.Equal(PdfOpenError.Missing, OpenError(null));

    [Fact]
    public void ARelativePath_IsRefused() =>
        Assert.Equal(PdfOpenError.Missing, Assert.Throws<PdfOpenException>(() => Run(_engine.OpenAsync("relative.pdf"))).Error);

    [Fact]
    public void AnEmptyFile_IsDamaged() => Assert.Equal(PdfOpenError.Damaged, OpenError([]));

    [Fact]
    public void ACorruptFile_IsDamaged() => Assert.Equal(PdfOpenError.Damaged, OpenError(PdfFixtures.Corrupt()));

    [Fact]
    public void ATruncatedFile_IsDamaged() => Assert.Equal(PdfOpenError.Damaged, OpenError(PdfFixtures.Truncated()));

    [Fact]
    public void NotAPdfAtAll_IsDamaged() => Assert.Equal(PdfOpenError.Damaged, OpenError(System.Text.Encoding.UTF8.GetBytes("<html>hello</html>")));

    [Fact]
    public void APasswordProtectedPdf_SaysSo() => Assert.Equal(PdfOpenError.PasswordRequired, OpenError(PdfFixtures.PasswordProtected()));

    [Fact]
    public void ALockedFile_IsUnreadable()
    {
        var path = _files.Write("locked.pdf", PdfFixtures.Pages(new FixturePage()));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(PdfOpenError.Unreadable, Assert.Throws<PdfOpenException>(() => Run(_engine.OpenAsync(path))).Error);
        }

        using var session = Run(_engine.OpenAsync(path)); // and fine once it is released
        Assert.Equal(1, session.PageCount);
    }

    [Fact]
    public void AfterFailures_TheEngineStillOpensDocuments()
    {
        for (var index = 0; index < 20; index++)
        {
            OpenError(PdfFixtures.Corrupt(), $"bad-{index}.pdf");
            OpenError(PdfFixtures.PasswordProtected(), $"locked-{index}.pdf");
        }

        using var session = Open(PdfFixtures.Pages(new FixturePage()));
        Assert.Equal(1, session.PageCount);
        Assert.Equal(1, _engine.OpenSessionCount);
    }

    // ------------------------------------------------------------------ rendering

    [Theory]
    [InlineData(96d / 72)]
    [InlineData(150d / 72)]
    [InlineData(200d / 72)]
    public void RenderingUsesDevicePixelsPerPoint(double pixelsPerPoint)
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792, Lines: ["Scale"])));
        var result = Run(session.RenderAsync(new PdfRenderRequest(0, pixelsPerPoint)));
        Assert.Equal((int)Math.Round(612 * pixelsPerPoint), result.Bitmap.PixelWidth);
        Assert.Equal((int)Math.Round(792 * pixelsPerPoint), result.Bitmap.PixelHeight);
        Assert.Equal(PixelFormats.Pbgra32, result.Bitmap.Format);
        Assert.True(result.Bitmap.IsFrozen);
    }

    [Fact]
    public void APageRendersWhiteWithDarkText_InTheRightPlace()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792, Lines: ["MMMMMMMMMM"])));
        var result = Run(session.RenderAsync(new PdfRenderRequest(0, 1)));
        var pixels = Pixels(result.Bitmap);
        var width = result.Bitmap.PixelWidth;
        Assert.Equal(0xFFFFFFFFu, pixels[0]); // white page, opaque
        Assert.Equal(0xFFFFFFFFu, pixels[^1]);
        // The text baseline is 90 pt below the top, from x = 72: dark pixels there, none at the bottom.
        var textBand = Enumerable.Range(80, 20).SelectMany(y => Enumerable.Range(72, 150).Select(x => pixels[y * width + x]));
        Assert.Contains(textBand, pixel => (pixel & 0xFF) < 0x40);
        var bottomBand = Enumerable.Range(700, 20).SelectMany(y => Enumerable.Range(72, 150).Select(x => pixels[y * width + x]));
        Assert.All(bottomBand, pixel => Assert.Equal(0xFFFFFFFFu, pixel));
    }

    [Fact]
    public void ARegionRender_IsExactlyThatPartOfTheFullPage()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792, Lines: ["Region", "of the page", "MMMMMMMMMM"])));
        var full = Run(session.RenderAsync(new PdfRenderRequest(0, 2)));
        var region = new PdfPixelRect(100, 120, 300, 200);
        var part = Run(session.RenderAsync(new PdfRenderRequest(0, 2, region)));
        Assert.Equal(region, part.Region);
        Assert.Equal((300, 200), (part.Bitmap.PixelWidth, part.Bitmap.PixelHeight));
        var fullPixels = Pixels(full.Bitmap);
        var partPixels = Pixels(part.Bitmap);
        var different = 0;
        for (var y = 0; y < 200; y++)
        for (var x = 0; x < 300; x++)
            if (partPixels[y * 300 + x] != fullPixels[(y + 120) * full.Bitmap.PixelWidth + x + 100]) different++;
        Assert.True(different < 300 * 200 / 200, $"{different} pixels differ"); // anti-aliasing at most
        Assert.Contains(partPixels, pixel => pixel != 0xFFFFFFFFu);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(25)]
    public void ABadScale_IsRefusedBeforeAnythingRuns(double scale)
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage()));
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(0, scale)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void ABadPageIndex_IsRefused(int page)
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage()));
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(page, 1)));
        Refused<ArgumentOutOfRangeException>(() => session.GetPageTextAsync(page));
        Refused<ArgumentOutOfRangeException>(() => session.HitTestCharacterAsync(page, new Point(0.5, 0.5), 1));
    }

    [Fact]
    public void RegionsOutsideThePage_AndHugeBitmaps_AreRefused()
    {
        // A hostile page size (14400 pt is the PDF limit; PDFium accepts more) cannot make the engine allocate gigabytes.
        using var session = Open(PdfFixtures.Pages(new FixturePage(612, 792), new FixturePage(14400, 14400)));
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(0, 1, new PdfPixelRect(600, 0, 50, 50))));
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(0, 1, new PdfPixelRect(-1, 0, 50, 50))));
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(0, 1, new PdfPixelRect(0, 0, 0, 50))));
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(1, 1))); // 207 MP
        Refused<ArgumentOutOfRangeException>(() => session.RenderAsync(new PdfRenderRequest(1, 10))); // side > 60 000
        // …but a sane region of the huge page renders.
        var part = Run(session.RenderAsync(new PdfRenderRequest(1, 1, new PdfPixelRect(1000, 1000, 800, 600))));
        Assert.Equal((800, 600), (part.Bitmap.PixelWidth, part.Bitmap.PixelHeight));
    }

    // ------------------------------------------------------------------ cancellation

    [Fact]
    public void ARenderCancelledBeforeItStarts_NeverRuns()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(Rectangles: 30_000)));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var task = session.RenderAsync(new PdfRenderRequest(0, 2), cancel.Token);
        Assert.ThrowsAny<OperationCanceledException>(() => Run(task));
    }

    [Fact]
    public void ARenderCancelledWhileRendering_StopsAtTheNextPausePoint()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(Rectangles: 200_000)));
        var full = Stopwatch.StartNew();
        Run(session.RenderAsync(new PdfRenderRequest(0, 3)));
        full.Stop();

        using var cancel = new CancellationTokenSource();
        var task = session.RenderAsync(new PdfRenderRequest(0, 3), cancel.Token);
        Thread.Sleep(TimeSpan.FromMilliseconds(Math.Min(40, full.ElapsedMilliseconds / 4)));
        var cancelledAt = Stopwatch.StartNew();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Run(task));
        Assert.True(cancelledAt.ElapsedMilliseconds < full.ElapsedMilliseconds / 2 + 50,
            $"stopped {cancelledAt.ElapsedMilliseconds} ms after the cancel; a full render takes {full.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void ManyStaleRequests_CancelledTogether_OnlyLetFreshWorkThrough()
    {
        using var session = Open(PdfFixtures.NumberedPages(40));
        using var stale = new CancellationTokenSource();
        var staleTasks = Enumerable.Range(0, 40).Select(page => session.RenderAsync(new PdfRenderRequest(page, 2, IsPrefetch: true), stale.Token)).ToList();
        stale.Cancel();
        var fresh = Run(session.RenderAsync(new PdfRenderRequest(39, 1)));
        Assert.Equal(39, fresh.PageIndex);
        Task.WaitAll([.. staleTasks.Select(task => task.ContinueWith(_ => { }))], TimeSpan.FromSeconds(10));
        Assert.True(staleTasks.Count(task => task.IsCanceled) >= 35, $"{staleTasks.Count(task => task.IsCanceled)} of 40 were dropped");
    }

    // ------------------------------------------------------------------ text

    [Fact]
    public void PageText_IsWhatThePageSays_AndHitTestsMatchItsBounds()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(Lines: ["Hello World 123", "Second line"])));
        var text = Run(session.GetPageTextAsync(0)).Text;
        Assert.Contains("Hello World 123", text);
        Assert.Contains("Second line", text);
        var index = text.IndexOf("World", StringComparison.Ordinal);
        var bounds = Run(session.GetTextBoundsAsync(0, index, 5));
        var word = Assert.Single(bounds);
        Assert.InRange(word.Top, 0.05, 0.15); // near the top of the page
        var centre = new Point(word.X + word.Width / 2, word.Y + word.Height / 2);
        var hit = Run(session.HitTestCharacterAsync(0, centre, 2));
        Assert.InRange(hit, index, index + 4);
        Assert.Equal(-1, Run(session.HitTestCharacterAsync(0, new Point(0.5, 0.95), 1))); // blank area
    }

    [Fact]
    public void EmptyRanges_HaveNoBounds()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(Lines: ["Hello"])));
        Assert.Empty(Run(session.GetTextBoundsAsync(0, 0, 0)));
        Assert.Empty(Run(session.GetTextBoundsAsync(0, 999, 3)));
        Assert.Empty(Run(session.GetTextBoundsAsync(0, -5, 3)));
    }

    [Fact]
    public void APageWithoutText_HasEmptyText()
    {
        using var session = Open(PdfFixtures.Pages(new FixturePage(Rectangles: 10)));
        Assert.Equal(string.Empty, Run(session.GetPageTextAsync(0)).Text);
    }

    // ------------------------------------------------------------------ lifetime and sharing

    [Fact]
    public void ADisposedSession_RefusesWork_AndReleasesTheFile()
    {
        var path = _files.Write("doc.pdf", PdfFixtures.Pages(new FixturePage()));
        var session = Run(_engine.OpenAsync(path));
        session.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
        Assert.True(session.IsDisposed);
        Assert.Equal(0, _engine.OpenSessionCount);
        Refused<ObjectDisposedException>(() => session.RenderAsync(new PdfRenderRequest(0, 1)));
        Refused<ObjectDisposedException>(() => session.GetPageTextAsync(0));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } // nobody holds it
        session.Dispose(); // twice is fine
    }

    [Fact]
    public void DisposingWhileRendersArePending_CancelsThem()
    {
        var session = Open(PdfFixtures.NumberedPages(30));
        var tasks = Enumerable.Range(0, 30).Select(page => session.RenderAsync(new PdfRenderRequest(page, 2))).ToList();
        session.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
        Task.WaitAll([.. tasks.Select(task => task.ContinueWith(_ => { }))], TimeSpan.FromSeconds(10));
        Assert.All(tasks, task => Assert.True(task.IsCompleted));
        Assert.Contains(tasks, task => task.IsCanceled || task.IsFaulted);
    }

    [Fact]
    public void WhileOpen_OtherAppsCanOpenRewriteAndDeleteTheFile()
    {
        var path = _files.Write("shared.pdf", PdfFixtures.NumberedPages(3));
        using var session = Run(_engine.OpenAsync(path));
        Run(session.RenderAsync(new PdfRenderRequest(0, 1)));

        // A PDF viewer (read, sharing read) and an editor (read-write) can open it.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) { }
        // A plain rename onto a file someone holds open is the one thing Windows refuses (MoveFileEx
        // without POSIX semantics). Editors save with ReplaceFile or write in place; both work, as does a delete.
        Assert.Throws<UnauthorizedAccessException>(() => File.Move(_files.Write("other.pdf", PdfFixtures.NumberedPages(1)), path, overwrite: true));
        File.Replace(_files.Write("replacement.pdf", PdfFixtures.NumberedPages(1)), path, null);
        File.Delete(path);
        Assert.False(File.Exists(path));

        // The open session still reads the bytes it opened.
        Assert.Equal(3, session.PageCount);
        Assert.Contains("Page 3", Run(session.GetPageTextAsync(2)).Text);
    }

    [Fact]
    public void ARewriteInPlaceWhileOpen_FailsPagesCleanly_NeverCrashes()
    {
        var path = _files.Write("rewritten.pdf", PdfFixtures.NumberedPages(5));
        using var session = Run(_engine.OpenAsync(path));
        Run(session.RenderAsync(new PdfRenderRequest(0, 1)));
        File.WriteAllBytes(path, PdfFixtures.Corrupt()); // another app overwrites the bytes under the reader

        for (var page = 0; page < 5; page++)
        {
            try
            {
                Run(session.RenderAsync(new PdfRenderRequest(page, 1)));
                Run(session.GetPageTextAsync(page));
            }
            catch (PdfPageException)
            {
                // An unreadable page is reported per page; the session and the app carry on.
            }
        }

        using var other = Open(PdfFixtures.NumberedPages(2), "other.pdf");
        Assert.Equal(2, other.PageCount);
    }

    [Fact]
    public void DisposingTheEngine_ClosesOpenDocuments()
    {
        var path = _files.Write("doc.pdf", PdfFixtures.Pages(new FixturePage()));
        var engine = new PdfiumEngine();
        var session = Run(engine.OpenAsync(path));
        engine.Dispose();
        Assert.True(session.IsDisposed);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Refused<ObjectDisposedException>(() => engine.OpenAsync(path));
    }

    internal static uint[] Pixels(BitmapSource bitmap)
    {
        var pixels = new uint[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }
}
