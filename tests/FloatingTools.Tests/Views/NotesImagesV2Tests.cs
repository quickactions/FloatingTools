using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FloatingTools.App.Converters;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Diagnostics;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N15 Images v2 in the real Notes view: decoded for the size shown; four subtle corner handles
/// resize smoothly from a drag-start snapshot (screen coordinates, so scrolling, reflow and a
/// right-to-left interface never feed back into the size), keeping the aspect ratio within the
/// page; one undo step per drag; a chosen size is relative to the page, so it follows the panel
/// without changing the note; a missing or damaged file shows a placeholder.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesImagesV2Tests
{
    private sealed class Host : IDisposable
    {
        /// <param name="fraction">The image's chosen relative size (null: none, as in notes saved before relative sizes).</param>
        public Host(double width = 420, bool readOnly = false, bool missing = false, byte[]? bytes = null, double? fraction = 0.5,
            double displayWidth = 300, FlowDirection direction = FlowDirection.LeftToRight, int linesAbove = 6)
        {
            Directory.CreateDirectory(Assets);
            var name = $"{Guid.NewGuid():N}.png";
            if (!missing) File.WriteAllBytes(Path.Combine(Assets, name), bytes ?? NotesMemoryProbeTests.Png(1600, 900, 7));
            var saved = new ImageNoteBlock { AssetFileName = name, NaturalWidth = 1600, NaturalHeight = 900, DisplayWidth = displayWidth };
            if (fraction is { } chosen) saved.SetChosenWidth(displayWidth, chosen);
            var note = new NoteDocument
            {
                Id = Guid.NewGuid(), Title = "Pictures", HasManualTitle = true, UpdatedAt = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero),
                Blocks = new ObservableCollection<NoteBlock>([
                    new TextNoteBlock { Text = string.Join("\n", Enumerable.Range(1, linesAbove).Select(line => $"Line {line} above")) },
                    saved,
                    new TextNoteBlock { Text = "After" }]),
            };
            Store = new JsonNotesStore(Path.Combine(Root, "notes.json"));
            Wait(Store.SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }));
            Vm = Open(readOnly);
            Vm.UiFlowDirection = direction;
            Image = Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
            View = new NotesToolView { DataContext = Vm, FlowDirection = direction };
            Window = new Window { Content = View, Width = width, Height = 360, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Drain();
        }

        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"notes-n15-{Guid.NewGuid():N}");
        public string Assets => Path.Combine(Root, "notes-assets");
        public JsonNotesStore Store { get; }
        public ImageNoteBlock Image { get; private set; }

        /// <summary>The image block now shown (undo and redo restore a copy of it).</summary>
        public ImageNoteBlock Refresh() => Image = Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
        public NotesToolViewModel Vm { get; }
        public NotesToolView View { get; }
        public Window Window { get; }
        public ScrollViewer Scroll => (ScrollViewer)View.FindName("NotePageScrollViewer");

        /// <summary>The page's room for images now.</summary>
        public double Available => ((FrameworkElement)View.FindName("NoteBlocksItemsControl")).ActualWidth - NoteImageLayout.HorizontalPagePadding;

        public NotesToolViewModel Open(bool readOnly = false)
        {
            INotesStore store = readOnly ? new ReadOnlyStore(Store) : Store;
            var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(Assets));
            Wait(vm.InitializeAsync());
            return vm;
        }

        public T Element<T>(string name) where T : FrameworkElement =>
            Descendants(View).OfType<T>().Single(element => element.Name == name && ReferenceEquals(element.DataContext, Image));

        public Image Picture => Element<Image>("NoteImage");

        public void Resize(double width)
        {
            Window.Width = width;
            Drain();
        }

        public void Drain()
        {
            Window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        }

        public void Wait(Task task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) PdfReader.PdfReaderHarness.Pump(10);
            task.GetAwaiter().GetResult();
        }

        public void DragCorner(string name, double dx, double dy) => DragPath(name, [new Vector(dx, dy)]);

        /// <summary>
        /// A corner drag along screen offsets from where it starts (as the mouse moves). Returns the
        /// image's shown width after each move; <paramref name="during"/> runs after each one, with
        /// the button still down (to change the layout in the middle of a drag).
        /// </summary>
        public List<double> DragPath(string name, IReadOnlyList<Vector> offsets, Action<int>? during = null, bool cancel = false)
        {
            var thumb = Element<Thumb>(name);
            var start = new Point(500, 500);
            var previous = NotesToolView.ScreenPointer;
            var widths = new List<double>();
            try
            {
                NotesToolView.ScreenPointer = _ => start;
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
                for (var step = 0; step < offsets.Count; step++)
                {
                    var offset = offsets[step];
                    NotesToolView.ScreenPointer = _ => start + offset;
                    thumb.RaiseEvent(new DragDeltaEventArgs(offset.X, offset.Y));
                    Drain();
                    widths.Add(Picture.Width);
                    during?.Invoke(step);
                }

                var last = offsets.Count > 0 ? offsets[^1] : default;
                thumb.RaiseEvent(new DragCompletedEventArgs(last.X, last.Y, cancel));
            }
            finally
            {
                NotesToolView.ScreenPointer = previous;
            }

            for (var pass = 0; pass < 20; pass++) PdfReader.PdfReaderHarness.Pump(10);
            Drain();
            return widths;
        }

        public void Dispose()
        {
            Window.Close();
            try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private sealed class ReadOnlyStore(INotesStore inner) : INotesStore
        {
            public async Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default)
            {
                var state = await inner.LoadAsync(cancellationToken);
                state.IsReadOnlyFutureFormat = true;
                return state;
            }

            public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => throw new InvalidOperationException("read-only");
        }
    }

    /// <summary>Offsets step × (dx, dy) for step = first, first + direction, …: a hand moving evenly.</summary>
    private static List<Vector> Steps(int count, double dx, double dy, int first = 1, int direction = 1) =>
        Enumerable.Range(0, count).Select(index => first + index * direction).Select(step => new Vector(step * dx, step * dy)).ToList();

    // ------------------------------------------------------------------ decoding

    [Theory]
    [InlineData(360, 1.0, 1920, 512)]
    [InlineData(360, 1.5, 1920, 768)]
    [InlineData(1000, 2.0, 1920, 0)]  // shown at (or beyond) its natural size: the whole picture
    [InlineData(0, 1.0, 1920, 256)]
    [InlineData(500, 1.0, 0, 512)]    // natural size unknown: the step that covers it
    [InlineData(300, 1.25, 640, 512)]
    public void TheDecodeWidth_CoversTheShownSizeAtTheDisplayScale(double shown, double scale, double natural, int expected) =>
        Assert.Equal(expected, NoteImageSourceConverter.DecodeWidth(shown, scale, natural));

    [Fact]
    public void ASmallImageIsDecodedSmall_AndLargerWhenItGrows() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 900, fraction: 0.3);
        var source = Assert.IsAssignableFrom<BitmapSource>(h.Picture.Source);
        var scale = VisualTreeHelper.GetDpi(h.Picture).PixelsPerDip;
        Assert.True(source.PixelWidth < 1600, $"{source.PixelWidth}"); // not the whole picture for a third of the page
        Assert.True(source.PixelWidth >= h.Picture.ActualWidth * scale - 0.5, $"{source.PixelWidth} for {h.Picture.ActualWidth} × {scale}");

        h.Wait(h.Vm.CommitImageResizeAsync(h.Image, h.Available, h.Available));
        h.Drain();
        var larger = Assert.IsAssignableFrom<BitmapSource>(h.Picture.Source);
        Assert.True(larger.PixelWidth > source.PixelWidth, $"{larger.PixelWidth} after {source.PixelWidth}");
        Assert.True(larger.PixelWidth >= h.Picture.ActualWidth * scale - 0.5);
        Assert.Equal(BitmapScalingMode.HighQuality, RenderOptions.GetBitmapScalingMode(h.Picture));
    });

    [Fact]
    public void ThePictureOfAnImageHeavyNote_IsAFractionOfTheFullOne_AndTheFileIsUntouched() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 420);
        var source = (BitmapSource)h.Picture.Source;
        var shown = (long)source.PixelWidth * source.PixelHeight * 4;
        var full = 1600L * 900 * 4;
        Assert.True(shown * 3 < full, $"{shown / 1024} KB shown for a {full / 1024} KB picture");
        using var stream = File.OpenRead(System.IO.Path.Combine(h.Assets, h.Image.AssetFileName));
        Assert.Equal(1600, BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].PixelWidth);
    });

    [Fact]
    public void ADrag_NeverDecodesOnEveryMove_OnlyOnceItEnds() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 700, fraction: 0.3);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        var decodes = NoteImageDecoder.DecodeCount;
        var shown = (BitmapSource)h.Picture.Source;
        h.DragPath("ImageResizeThumb", Steps(30, 3, 0), during: _ => Assert.Same(shown, h.Picture.Source)); // stretched while dragging
        Assert.InRange(NoteImageDecoder.DecodeCount - decodes, 0, 1); // the new size, once
    });

    // ------------------------------------------------------------------ the handles

    private static readonly string[] Corners = ["ImageResizeThumb", "ImageResizeThumbTopLeft", "ImageResizeThumbTopRight", "ImageResizeThumbBottomLeft"];

    [Fact]
    public void FourCornerHandles_ShowOnASelectedImage_OfAnEditableNote() => WpfTestApplication.Run(() =>
    {
        using var h = new Host();
        Assert.All(Corners, name => Assert.Equal(Visibility.Collapsed, h.Element<Thumb>(name).Visibility));
        h.Vm.SelectImage(h.Image);
        h.Drain();
        Assert.All(Corners, name => Assert.Equal(Visibility.Visible, h.Element<Thumb>(name).Visibility));
        var surface = h.Element<Border>("ImageSelectionSurface");
        var bounds = surface.TransformToAncestor(h.View).TransformBounds(new Rect(surface.RenderSize));
        foreach (var name in Corners)
        {
            var thumb = h.Element<Thumb>(name);
            var centre = thumb.TransformToAncestor(h.View).Transform(new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2));
            var near = new[] { bounds.TopLeft, bounds.TopRight, bounds.BottomLeft, bounds.BottomRight }.Min(corner => (corner - centre).Length);
            Assert.True(near < 6, $"{name} sits on a corner ({near})");
            Assert.True(thumb.ActualWidth <= 8, "subtle");
        }
    });

    [Fact]
    public void AReadOnlyNote_ShowsNoHandles_AndCannotBeResized() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(readOnly: true);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        Assert.All(Corners, name => Assert.Equal(Visibility.Collapsed, h.Element<Thumb>(name).Visibility));
        h.DragCorner("ImageResizeThumb", 60, 0);
        Assert.Equal(300, h.Image.DisplayWidth);
        Assert.Equal(0.5, h.Image.WidthFraction);
    });

    // ------------------------------------------------------------------ resizing

    [Theory]
    [InlineData("ImageResizeThumb", 2, 1.125)]            // out = right and down
    [InlineData("ImageResizeThumbBottomLeft", -2, 1.125)] // left and down
    [InlineData("ImageResizeThumbTopLeft", -2, -1.125)]   // left and up
    [InlineData("ImageResizeThumbTopRight", 2, -1.125)]   // right and up
    public void EveryCorner_ResizesSmoothlyOutAndBack_KeepingTheAspectRatio(string corner, double dx, double dy) => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 700, fraction: 0.4);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        var start = h.Picture.ActualWidth;
        var path = Steps(40, dx, dy).Concat(Steps(55, dx, dy, first: 39, direction: -1)).ToList(); // out 40 steps, back past the start
        var widths = h.DragPath(corner, path);
        var steps = widths.Zip(widths.Skip(1), (a, b) => b - a).ToList();
        Assert.True(steps.Take(39).All(step => step > 0), $"{corner} going out: {string.Join(" ", steps.Take(39).Select(step => step.ToString("0.0")))}");
        Assert.True(steps.Skip(40).All(step => step < 0), $"{corner} coming back");
        Assert.True(steps.Max(Math.Abs) <= 6, $"{corner}: a step of {steps.Max(Math.Abs):0.0} for a 2-pixel move");
        Assert.True(widths.Max() > start + 100, $"{corner}: {start:0} → {widths.Max():0}");
        Assert.True(h.Image.DisplayWidth < start - 20, $"{corner}: back to {h.Image.DisplayWidth:0} from {start:0}");
        Assert.Equal(16d / 9, h.Picture.ActualWidth / h.Picture.ActualHeight, 2);
    });

    [Fact]
    public void ADragOutSideways_WhileDriftingBack_NeverFlipsBetweenGrowingAndShrinking() => WpfTestApplication.Run(() =>
    {
        // Near the bottom of the page a bottom corner is often dragged out sideways while the hand
        // drifts up. Choosing the larger axis flipped the size between big and small there.
        using var h = new Host(width: 700, fraction: 0.4);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        var path = Enumerable.Range(1, 60).Select(step => new Vector(step * 1.5, -step * 1.5 * 2 * 9 / 16.0 / 1.0)).ToList(); // equal and opposite estimates
        var widths = h.DragPath("ImageResizeThumb", path);
        var steps = widths.Zip(widths.Skip(1), (a, b) => Math.Abs(b - a)).ToList();
        Assert.True(steps.Max() <= 3, $"a step of {steps.Max():0.0}");
        Assert.True(widths.Max() - widths.Min() <= 10, $"{widths.Min():0}..{widths.Max():0}");
    });

    [Fact]
    public void ThePageScrollingOrReflowingDuringADrag_DoesNotMoveTheSize() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 600, fraction: 0.4, linesAbove: 30);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        Assert.True(h.Scroll.ScrollableHeight > 150, $"{h.Scroll.ScrollableHeight}");
        h.Scroll.ScrollToVerticalOffset(60);
        h.Drain();
        var widths = h.DragPath("ImageResizeThumb", Enumerable.Repeat(new Vector(40, 22.5), 6).ToList(), during: step =>
        {
            // The pointer holds still while the page moves under it.
            h.Scroll.ScrollToVerticalOffset(step % 2 == 0 ? 0 : 120);
            h.Drain();
        });
        Assert.Single(widths.Distinct());
    });

    [Theory]
    [InlineData("ImageResizeThumbTopLeft")]
    [InlineData("ImageResizeThumb")]
    public void AtTheEndOfTheNote_AGrowingPicture_DoesNotScrollThePage(string corner) => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 600, fraction: 0.4, linesAbove: 30);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        h.Scroll.ScrollToEnd(); // as the End key does
        h.Drain();
        var offset = h.Scroll.VerticalOffset;
        Assert.True(offset > 100, $"{offset}");
        var outward = corner == "ImageResizeThumb" ? new Vector(4, 2.25) : new Vector(-4, -2.25);
        var offsets = new List<double>();
        var widths = h.DragPath(corner, Enumerable.Range(1, 12).Select(step => outward * step).ToList(), during: _ => offsets.Add(h.Scroll.VerticalOffset));
        Assert.True(widths[^1] > widths[0] + 40, $"{widths[0]} → {widths[^1]}");
        Assert.All(offsets, value => Assert.Equal(offset, value, 0.5));
    });

    [Fact]
    public void InAHebrewInterface_EveryCornerGrowsOutwardOnTheScreen() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 600, fraction: 0.4, direction: FlowDirection.RightToLeft);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        var start = h.Picture.ActualWidth;
        Assert.True(h.DragPath("ImageResizeThumb", Steps(10, 3, 1.7)).Last() > start + 20); // right and down on the screen
        var grown = h.Image.DisplayWidth;
        Assert.True(h.DragPath("ImageResizeThumbBottomLeft", Steps(10, -3, 1.7)).Last() > grown + 20); // left and down on the screen
    });

    [Fact]
    public void AnImageNeverGrowsBeyondThePage_NorBelowItsMinimum() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 420);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        h.DragCorner("ImageResizeThumb", 2000, 0);
        Assert.Equal(h.Available, h.Image.DisplayWidth, 1);
        Assert.Equal(1, h.Image.WidthFraction!.Value, 3);
        h.DragCorner("ImageResizeThumb", -4000, 0);
        Assert.Equal(NoteImageLayout.MinimumWidth, h.Image.DisplayWidth);
    });

    [Fact]
    public void ADragIsOneUndoStep_ACancelledOrUnmovedDragNone() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 700, fraction: 0.4);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        var start = h.Picture.ActualWidth;
        h.DragPath("ImageResizeThumb", Steps(20, 2, 1.125));
        var resized = h.Image.DisplayWidth;
        var fraction = h.Image.WidthFraction;
        Assert.Equal(start + FloatingTools.App.Controls.NotesImageResizeState.Blend(80, 22.5 * 16 / 9), resized, 1);
        h.Wait(h.Vm.UndoDocumentOperationAsync());
        h.Drain();
        var restored = h.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
        Assert.Equal((300d, 0.4), (restored.DisplayWidth, restored.WidthFraction!.Value));
        Assert.False(h.Vm.CanUndoDocumentOperation); // the whole drag was one step
        h.Wait(h.Vm.RedoDocumentOperationAsync());
        h.Drain();
        var redone = h.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
        Assert.Equal((resized, fraction), (redone.DisplayWidth, redone.WidthFraction));

        var image = h.Refresh();
        h.Vm.SelectImage(image);
        h.Drain();
        var undoable = h.Vm.CanUndoDocumentOperation;
        h.DragPath("ImageResizeThumb", Steps(10, 3, 0), cancel: true); // Esc / lost capture
        Assert.Equal(resized, image.DisplayWidth);
        Assert.Null(image.PreviewWidth);
        h.DragPath("ImageResizeThumb", []); // a press without a move
        Assert.Equal(resized, image.DisplayWidth);
        Assert.Equal(undoable, h.Vm.CanUndoDocumentOperation);
        Assert.Null(System.Windows.Input.Mouse.Captured);
    });

    // ------------------------------------------------------------------ relative sizes

    [Theory]
    [InlineData(420, 700)]  // standard → large side dock
    [InlineData(700, 420)]  // large → standard
    [InlineData(420, 1100)] // side → top dock
    public void AChosenSizeIsRelativeToThePage_AcrossPanelSizes_WithoutChangingTheNote(double from, double to) => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: from, fraction: 0.5);
        var modified = h.Vm.ActiveNote!.UpdatedAt;
        var undoable = h.Vm.CanUndoDocumentOperation;
        Assert.Equal(0.5 * h.Available, h.Picture.ActualWidth, 1);
        for (var round = 0; round < 6; round++)
        {
            h.Resize(to);
            Assert.Equal(0.5 * h.Available, h.Picture.ActualWidth, 1);
            Assert.Equal(16d / 9, h.Picture.ActualWidth / h.Picture.ActualHeight, 2);
            h.Resize(from);
            Assert.Equal(0.5 * h.Available, h.Picture.ActualWidth, 1); // no drift, however often
        }

        Assert.Equal((300d, 0.5), (h.Image.DisplayWidth, h.Image.WidthFraction!.Value)); // the note is unchanged
        Assert.Equal(modified, h.Vm.ActiveNote!.UpdatedAt);
        Assert.Equal(undoable, h.Vm.CanUndoDocumentOperation);
    });

    [Fact]
    public void AResizedImageKeepsItsShareOfThePage_InTheOtherPanel_AndAfterReopening() => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: 420, fraction: 0.5);
        h.Vm.SelectImage(h.Image);
        h.Drain();
        var small = h.Available;
        h.DragCorner("ImageResizeThumb", -0.05 * small, 0); // a tenth of the page narrower: about 40% of it
        var share = h.Picture.ActualWidth / small;
        Assert.Equal(share, h.Image.WidthFraction!.Value, 3);
        h.Resize(800);
        Assert.Equal(share * h.Available, h.Picture.ActualWidth, 1);

        var again = h.Open();
        var reopened = again.ActiveBlocks.OfType<ImageNoteBlock>().Single();
        Assert.Equal(share, reopened.WidthFraction!.Value, 6);
        Assert.True(reopened.HasValidWidthFraction);
        Assert.Contains("\"widthFraction\"", File.ReadAllText(System.IO.Path.Combine(h.Root, "notes.json")));
    });

    [Theory]
    [InlineData(420)]
    [InlineData(1100)]
    public void ThePictureNeverExceedsThePage(double width) => WpfTestApplication.Run(() =>
    {
        using var h = new Host(width: width, fraction: 1);
        Assert.Equal(h.Available, h.Picture.ActualWidth, 1);
        Assert.True(h.Picture.ActualWidth <= h.Available + 0.5);
    });

    // ------------------------------------------------------------------ images saved before relative sizes

    [Fact]
    public void AnOlderChosenWidth_LooksAsBeforeInTheStandardPanel_AndScalesInTheOthers() => WpfTestApplication.Run(() =>
    {
        var width = NoteImageLayout.LegacyReferenceWidth / 2; // half of the standard panel's page
        using var h = new Host(width: 700, fraction: null, displayWidth: width);
        Assert.False(h.Image.HasValidWidthFraction);
        Assert.Equal(0.5 * h.Available, h.Picture.ActualWidth, 1);
        Assert.Equal(width, h.Image.DisplayWidth); // read, never written
        Assert.Null(h.Image.WidthFraction);
    });

    [Fact]
    public void AnImageNeverResized_IsShownAtItsNaturalSize_NeverEnlarged() => WpfTestApplication.Run(() =>
    {
        var small = NotesMemoryProbeTests.Png(200, 100, 2);
        using var h = new Host(width: 1100, fraction: null, displayWidth: 1600, bytes: small);
        h.Image.NaturalWidth = 200; // a small picture, inserted at its own width
        h.Image.NaturalHeight = 100;
        h.Image.DisplayWidth = 200;
        h.Drain();
        Assert.Equal(200, h.Picture.ActualWidth, 1);
    });

    [Fact]
    public void AStaleRelativeSize_FromAnOlderBuildsResize_IsNotUsed() => WpfTestApplication.Run(() =>
    {
        var image = new ImageNoteBlock { NaturalWidth = 1600, NaturalHeight = 900 };
        image.SetChosenWidth(300, 0.5);
        Assert.True(image.HasValidWidthFraction);
        image.DisplayWidth = 200; // an older build resized it: only the width changes
        Assert.False(image.HasValidWidthFraction);
        Assert.Equal(Math.Min(1, 200 / NoteImageLayout.LegacyReferenceWidth) * 500, NoteImageLayout.Width(image, 500), 6);
    });

    // ------------------------------------------------------------------ missing and damaged files

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMissingOrDamagedPicture_ShowsAPlaceholderOfItsSize(bool missing) => WpfTestApplication.Run(() =>
    {
        using var h = new Host(missing: missing, bytes: missing ? null : [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6]);
        Assert.Null(h.Picture.Source);
        var placeholder = h.Element<Border>("ImageUnavailable");
        Assert.Equal(Visibility.Visible, placeholder.Visibility);
        Assert.Equal(Math.Max(160, 0.5 * h.Available), placeholder.ActualWidth, 1);
        Assert.Equal("Image unavailable", System.Windows.Automation.AutomationProperties.GetName(placeholder));
        Assert.Contains(h.Vm.ActiveBlocks.OfType<TextNoteBlock>(), block => block.Text == "After");
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
