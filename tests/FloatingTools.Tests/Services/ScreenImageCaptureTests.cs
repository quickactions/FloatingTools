using System.Windows;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

/// <summary>
/// The raw image boundary shared by Translation (then OCR) and Notes (then an image asset).
/// </summary>
public sealed class ScreenImageCaptureTests
{
    [Fact]
    public void Success_ReturnsCallerOwnedPixelsAndBalancesLifecycle()
        => Run(harness =>
        {
            harness.Overlay.Selection.SetResult(new PixelRect(0, 0, 10, 10));
            using var result = harness.Capture();

            Assert.Equal(ScreenImageCaptureStatus.Captured, result.Status);
            Assert.Equal([1, 2, 3], result.Image!.Data.ToArray());
            Assert.Equal((1, 1), (harness.Starting, harness.Finished));
            Assert.True(harness.SelectionCompleted);
            Assert.True(harness.Overlay.Closed);
            Assert.False(harness.Service.IsCapturing);
            Assert.Equal(0, harness.Ocr.Calls);
        });

    [Fact]
    public void Cancel_ReturnsNoImageWithoutCapturingAndStillRestores()
        => Run(harness =>
        {
            harness.Overlay.Selection.SetResult(null);
            using var result = harness.Capture();

            Assert.Equal(ScreenImageCaptureStatus.Cancelled, result.Status);
            Assert.Null(result.Image);
            Assert.Equal(0, harness.Region.Calls);
            Assert.Equal((1, 1), (harness.Starting, harness.Finished));
            Assert.False(harness.SelectionCompleted);
            Assert.True(harness.Overlay.Closed);
            Assert.False(harness.Service.IsCapturing);
        });

    [Theory]
    [InlineData("overlay")]
    [InlineData("pixels")]
    public void Failure_ReturnsNoImageAndStillRestores(string failure)
        => Run(harness =>
        {
            if (failure == "overlay")
                harness.Overlay.Selection.SetException(new InvalidOperationException("overlay"));
            else
            {
                harness.Region.Failure = new InvalidOperationException("pixels");
                harness.Overlay.Selection.SetResult(new PixelRect(0, 0, 10, 10));
            }
            using var result = harness.Capture();

            Assert.Equal(ScreenImageCaptureStatus.Failed, result.Status);
            Assert.Null(result.Image);
            Assert.Equal((1, 1), (harness.Starting, harness.Finished));
            Assert.True(harness.Overlay.Closed);
            Assert.False(harness.Service.IsCapturing);
        });

    [Fact]
    public void RestoreFailureAfterPixels_DisposesTheCapturedImage()
        => Run(harness =>
        {
            harness.Service.CaptureFinished += (_, _) => throw new InvalidOperationException("restore");
            harness.Overlay.Selection.SetResult(new PixelRect(0, 0, 10, 10));
            using var result = harness.Capture();

            Assert.Equal(ScreenImageCaptureStatus.Failed, result.Status);
            Assert.Throws<ObjectDisposedException>(() => harness.Region.LastImage!.Data);
            Assert.False(harness.Service.IsCapturing);
        });

    [Fact]
    public void ZeroSizeRegion_FailsWithoutAnImage()
        => Run(harness =>
        {
            harness.Overlay.Selection.SetResult(new PixelRect(5, 5, 5, 5));
            using var result = harness.Capture();

            Assert.Equal(ScreenImageCaptureStatus.Failed, result.Status);
            Assert.Null(result.Image);
            Assert.Equal((1, 1), (harness.Starting, harness.Finished));
        }, realRegionCapture: true);

    [Fact]
    public void BusyCapture_DoesNotStartASecondSession()
        => Run(harness =>
        {
            var first = harness.Service.CaptureImageAsync();
            Drain();
            var second = harness.Service.CaptureImageAsync();
            Assert.True(second.IsCompleted);
            Assert.Equal(ScreenImageCaptureStatus.Cancelled, second.Result.Status);
            Assert.Equal(1, harness.Starting);

            harness.Overlay.Selection.SetResult(null);
            Wait(first);
            Assert.Equal((1, 1), (harness.Starting, harness.Finished));
        });

    private static void Run(Action<Harness> test, bool realRegionCapture = false)
        => WpfTestApplication.Run(() => test(new Harness(realRegionCapture)));

    private sealed class Harness
    {
        public Harness(bool realRegionCapture)
        {
            var placement = new WindowPlacementService();
            Service = new ScreenTextCaptureService(
                placement,
                realRegionCapture ? new WindowsScreenRegionCaptureService() : Region,
                Ocr,
                _ => Overlay,
                () => placement.GetMonitors().First(monitor => monitor.IsPrimary));
            Service.CaptureStarting += (_, _) => Starting++;
            Service.CaptureFinished += (_, e) =>
            {
                Finished++;
                SelectionCompleted = e.SelectionCompleted;
            };
        }

        public ScreenTextCaptureService Service { get; }
        public ControlledOverlay Overlay { get; } = new();
        public RecordingRegionCapture Region { get; } = new();
        public CountingOcr Ocr { get; } = new();
        public int Starting { get; private set; }
        public int Finished { get; private set; }
        public bool SelectionCompleted { get; private set; }

        public ScreenImageCaptureResult Capture()
        {
            var task = Service.CaptureImageAsync();
            Wait(task);
            Assert.True(task.IsCompleted);
            return task.Result;
        }
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(
        DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private static void Wait(Task task)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(5) };
        timeout.Tick += (_, _) => frame.Continue = false;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false)), TaskScheduler.Default);
        timeout.Start();
        Dispatcher.PushFrame(frame);
        timeout.Stop();
    }

    private sealed class ControlledOverlay : IScreenCaptureOverlay
    {
        public Window? Owner { get; set; }
        public bool Closed { get; private set; }
        public TaskCompletionSource<PixelRect?> Selection { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PixelRect?> SelectAsync() => Selection.Task;
        public void CloseOverlay() { Closed = true; Selection.TrySetResult(null); }
    }

    private sealed class RecordingRegionCapture : IScreenRegionCaptureService
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }
        public CapturedScreenImage? LastImage { get; private set; }

        public Task<CapturedScreenImage> CaptureAsync(PixelRect region, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Failure is not null) return Task.FromException<CapturedScreenImage>(Failure);
            LastImage = new CapturedScreenImage([1, 2, 3]);
            return Task.FromResult(LastImage);
        }
    }

    private sealed class CountingOcr : ILocalOcrService
    {
        public int Calls { get; private set; }

        public Task<OcrRecognition> RecognizeAsync(CapturedScreenImage image, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(OcrRecognition.FromText("text"));
        }

        public void Dispose() { }
    }
}
