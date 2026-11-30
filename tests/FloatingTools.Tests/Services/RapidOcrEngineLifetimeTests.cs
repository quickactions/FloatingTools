using System.IO;
using FloatingTools.App.Services;
using FloatingTools.Tests.TestSupport;
using SkiaSharp;

namespace FloatingTools.Tests.Services;

/// <summary>
/// The RapidOCR engine's lifetime: lazy load, idle release on a manual clock, and the rule that
/// a release never happens while a request is running or waiting. Real models, small images.
/// </summary>
public sealed class RapidOcrEngineLifetimeTests
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMinutes(2);
    private static string ModelsDirectory => Path.Combine(AppContext.BaseDirectory, "models", "v5");

    private static RapidOcrLocalOcrService CreateService(ManualTimeProvider time) =>
        new(ModelsDirectory, RapidOcrEngineOptions.Default with { IdleRelease = IdleDelay }, time);

    private static async Task<CapturedScreenImage> HelloImageAsync() =>
        new(await RapidOcrLocalOcrServiceTests.RenderBmpAsync("HELLO WORLD"));

    [Fact]
    public async Task Engine_LoadsLazilyAndIsReleasedAfterTheIdleDelay()
    {
        var time = new ManualTimeProvider();
        using var service = CreateService(time);
        Assert.False(service.IsEngineLoaded);
        Assert.Equal(0, service.LoadCount);

        using (var image = await HelloImageAsync())
        {
            var first = await service.RecognizeAsync(image);
            Assert.Contains("HELLO", first.Text, StringComparison.OrdinalIgnoreCase);
            Assert.True(first.Timings.InitializationMilliseconds > 0);
        }

        Assert.True(service.IsEngineLoaded);
        Assert.True(service.IsIdleReleaseScheduled);

        time.Advance(IdleDelay - TimeSpan.FromSeconds(1));
        Assert.True(service.IsEngineLoaded);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.False(service.IsEngineLoaded);
        Assert.False(service.IsIdleReleaseScheduled);

        using (var image = await HelloImageAsync())
        {
            var again = await service.RecognizeAsync(image);
            Assert.Contains("WORLD", again.Text, StringComparison.OrdinalIgnoreCase);
            Assert.True(again.Timings.InitializationMilliseconds > 0);
        }

        Assert.Equal(2, service.LoadCount);
    }

    [Fact]
    public async Task EveryRequestPushesTheIdleDeadlineBack()
    {
        var time = new ManualTimeProvider();
        using var service = CreateService(time);
        using (var image = await HelloImageAsync()) await service.RecognizeAsync(image);

        time.Advance(TimeSpan.FromMinutes(1.5));
        using (var image = await HelloImageAsync())
        {
            var warm = await service.RecognizeAsync(image);
            Assert.Equal(0, warm.Timings.InitializationMilliseconds);
        }

        time.Advance(TimeSpan.FromMinutes(1.5));
        Assert.True(service.IsEngineLoaded);
        time.Advance(TimeSpan.FromMinutes(0.5));
        Assert.False(service.IsEngineLoaded);
        Assert.Equal(1, service.LoadCount);
    }

    [Fact]
    public async Task ReleaseIsRefusedWhileARequestIsPending()
    {
        var time = new ManualTimeProvider();
        using var service = CreateService(time);
        using (var image = await HelloImageAsync()) await service.RecognizeAsync(image);

        using var next = await HelloImageAsync();
        var running = service.RecognizeAsync(next);
        // The request counts as pending synchronously, before it reaches the engine, and a
        // recognition takes far longer than the next statement.
        Assert.Equal(1, service.PendingRequests);
        Assert.False(service.IsIdleReleaseScheduled);
        Assert.False(service.TryReleaseIdleEngine());
        Assert.True(service.IsEngineLoaded);

        var result = await running;
        Assert.Contains("HELLO", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(service.IsEngineLoaded);
        Assert.Equal(1, service.LoadCount);
        Assert.Equal(0, service.PendingRequests);
        Assert.True(service.TryReleaseIdleEngine());
        Assert.False(service.IsEngineLoaded);
        Assert.False(service.TryReleaseIdleEngine());
    }

    [Fact]
    public async Task ConcurrentRequestsShareOneEngineAndAllSucceed()
    {
        var time = new ManualTimeProvider();
        using var service = CreateService(time);
        var images = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => HelloImageAsync()));
        try
        {
            var results = await Task.WhenAll(images.Select(image => service.RecognizeAsync(image)));

            Assert.All(results, result => Assert.Contains("HELLO", result.Text, StringComparison.OrdinalIgnoreCase));
            Assert.Single(results.Select(result => result.Text).Distinct());
            Assert.Equal(1, service.LoadCount);
            Assert.Equal(0, service.PendingRequests);
            Assert.True(service.IsIdleReleaseScheduled);
        }
        finally
        {
            foreach (var image in images) image.Dispose();
        }
    }

    [Fact]
    public async Task CancellingAQueuedRequestLeavesTheRunningOneAndTheCountsIntact()
    {
        var time = new ManualTimeProvider();
        using var service = CreateService(time);
        using var first = await HelloImageAsync();
        using var second = await HelloImageAsync();
        using var cancellation = new CancellationTokenSource();

        var running = service.RecognizeAsync(first);
        var queued = service.RecognizeAsync(second, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        var result = await running;
        Assert.Contains("HELLO", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, service.PendingRequests);
        Assert.True(service.IsIdleReleaseScheduled);
    }

    [Fact]
    public async Task DisposeWaitsForTheRunningRequestAndFailsTheWaitingOnes()
    {
        var time = new ManualTimeProvider();
        var service = CreateService(time);
        using var first = await HelloImageAsync();
        using var second = await HelloImageAsync();

        var running = service.RecognizeAsync(first);
        var waiting = service.RecognizeAsync(second);
        await Task.Run(service.Dispose);

        // Whichever request held the engine finished normally; one that had not reached it fails.
        var outcomes = await Task.WhenAll(Outcome(running), Outcome(waiting));
        Assert.All(outcomes, outcome => Assert.True(outcome is "ok" or "disposed", outcome));
        Assert.False(service.IsEngineLoaded);
        Assert.Equal(0, time.ActiveTimers);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.RecognizeAsync(first));

        static async Task<string> Outcome(Task<OcrRecognition> task)
        {
            try
            {
                await task;
                return "ok";
            }
            catch (ObjectDisposedException)
            {
                return "disposed";
            }
            catch (Exception exception)
            {
                return exception.GetType().Name;
            }
        }
    }

    [Fact]
    public async Task RecognitionReportsLinesBoundsAndStageTimings()
    {
        var time = new ManualTimeProvider();
        using var service = CreateService(time);
        using var image = await HelloImageAsync();

        var result = await service.RecognizeAsync(image);

        var line = Assert.Single(result.Lines);
        Assert.Contains("HELLO", line.Text, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(line.Confidence, 0.5, 1.0);
        Assert.True(line.Bounds.Width > 100 && line.Bounds.Height > 10);
        Assert.True(result.Timings.DetectionMilliseconds > 0);
        Assert.True(result.Timings.RecognitionMilliseconds > 0);
        Assert.True(result.Timings.TotalMilliseconds >= result.Timings.DetectionMilliseconds);
    }

    [Fact]
    public void OpaqueConversion_KeepsEveryColourChannelAndOnlyForcesAlpha()
    {
        var info = new SKImageInfo(3, 2, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var source = new SKBitmap(info);
        var colours = new[]
        {
            new SKColor(255, 0, 0, 0), new SKColor(0, 255, 0, 0), new SKColor(0, 0, 255, 0),
            new SKColor(12, 34, 56, 0), new SKColor(255, 255, 255, 0), new SKColor(1, 2, 3, 128)
        };
        // Raw bytes, as a decoded capture BMP has them (SetPixel would drop colour at alpha 0).
        var pixels = source.GetPixelSpan();
        for (var index = 0; index < colours.Length; index++)
        {
            var offset = (index / 3) * source.RowBytes + (index % 3) * 4;
            pixels[offset] = colours[index].Blue;
            pixels[offset + 1] = colours[index].Green;
            pixels[offset + 2] = colours[index].Red;
            pixels[offset + 3] = colours[index].Alpha;
        }

        using var opaque = RapidOcrLocalOcrService.CreateOpaqueBitmapIfNeeded(source);

        Assert.NotNull(opaque);
        Assert.Equal(SKAlphaType.Opaque, opaque.AlphaType);
        for (var index = 0; index < colours.Length; index++)
        {
            var pixel = opaque.GetPixel(index % 3, index / 3);
            Assert.Equal(colours[index].WithAlpha(255), pixel);
        }
    }

    [Fact]
    public void OpaqueConversion_LeavesAnOpaqueBitmapAlone()
    {
        using var source = new SKBitmap(new SKImageInfo(2, 2, SKColorType.Bgra8888, SKAlphaType.Opaque));

        Assert.Null(RapidOcrLocalOcrService.CreateOpaqueBitmapIfNeeded(source));
    }
}

public sealed class IdleReleaseTimerTests
{
    [Fact]
    public void Release_RunsOnceAfterTheDelay()
    {
        var time = new ManualTimeProvider();
        var released = 0;
        using var timer = new IdleReleaseTimer(TimeSpan.FromSeconds(10), () => released++, time);

        timer.Restart();
        time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(0, released);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, released);
        Assert.False(timer.IsScheduled);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, released);
    }

    [Fact]
    public void Restart_PushesTheDeadlineBackAndCancelStopsIt()
    {
        var time = new ManualTimeProvider();
        var released = 0;
        using var timer = new IdleReleaseTimer(TimeSpan.FromSeconds(10), () => released++, time);

        timer.Restart();
        time.Advance(TimeSpan.FromSeconds(8));
        timer.Restart();
        time.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(0, released);
        Assert.Equal(1, time.ActiveTimers);

        timer.Cancel();
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, released);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public void Dispose_StopsTheCountdownAndIgnoresLaterRestarts()
    {
        var time = new ManualTimeProvider();
        var released = 0;
        var timer = new IdleReleaseTimer(TimeSpan.FromSeconds(10), () => released++, time);

        timer.Restart();
        timer.Dispose();
        timer.Restart();
        time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(0, released);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public void AFailingReleaseIsContained()
    {
        var time = new ManualTimeProvider();
        using var timer = new IdleReleaseTimer(TimeSpan.FromSeconds(1), () => throw new InvalidOperationException(), time);

        timer.Restart();
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(timer.IsScheduled);
    }

    [Fact]
    public void InfiniteDelayNeverSchedules()
    {
        var time = new ManualTimeProvider();
        using var timer = new IdleReleaseTimer(Timeout.InfiniteTimeSpan, () => throw new InvalidOperationException(), time);

        timer.Restart();

        Assert.False(timer.IsScheduled);
        Assert.Throws<ArgumentOutOfRangeException>(() => new IdleReleaseTimer(TimeSpan.Zero, () => { }, time));
    }
}
