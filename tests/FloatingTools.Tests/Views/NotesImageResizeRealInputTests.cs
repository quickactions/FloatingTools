using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Controls.NoteRichText;
using FloatingTools.Tests.Diagnostics;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// Image corner resizing with the real OS mouse, as in the user's recording: a small panel, text
/// above, the picture near the bottom of the viewport, a slow real drag of each corner out and
/// back. The size must follow the pointer smoothly (no jumps, no oscillation between sizes), the
/// page must not scroll under the pointer, reversing must shrink it again, and the drag is one
/// undo step. Opt-in: FLOATINGTOOLS_REAL_INPUT=1; input is only sent while the window is in front.
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesImageResizeRealInputTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("ImageResizeThumb", 1, 1, FlowDirection.LeftToRight, "diagonal")]
    [InlineData("ImageResizeThumb", 1, 1, FlowDirection.LeftToRight, "sidewaysDriftingUp")]
    [InlineData("ImageResizeThumbBottomLeft", -1, 1, FlowDirection.LeftToRight, "sidewaysDriftingUp")]
    [InlineData("ImageResizeThumb", 1, 1, FlowDirection.LeftToRight, "downPastTheViewport")]
    [InlineData("ImageResizeThumbBottomLeft", -1, 1, FlowDirection.RightToLeft, "downPastTheViewport")]
    [InlineData("ImageResizeThumbBottomLeft", -1, 1, FlowDirection.LeftToRight, "diagonal")]
    [InlineData("ImageResizeThumbTopRight", 1, -1, FlowDirection.LeftToRight, "diagonal")]
    [InlineData("ImageResizeThumbTopLeft", -1, -1, FlowDirection.LeftToRight, "diagonal")]
    [InlineData("ImageResizeThumb", 1, 1, FlowDirection.RightToLeft, "diagonal")]
    [InlineData("ImageResizeThumbBottomLeft", -1, 1, FlowDirection.RightToLeft, "diagonal")]
    [InlineData("ImageResizeThumbTopLeft", -1, -1, FlowDirection.LeftToRight, "diagonalAtTheEnd")]
    [InlineData("ImageResizeThumb", 1, 1, FlowDirection.LeftToRight, "diagonalAtTheEnd")]
    public void ARealCornerDrag_ResizesSmoothly_AndBack(string corner, int outX, int outY, FlowDirection interfaceDirection, string motion)
    {
        if (Environment.GetEnvironmentVariable("FLOATINGTOOLS_REAL_INPUT") != "1")
        {
            output.WriteLine("Skipped: set FLOATINGTOOLS_REAL_INPUT=1 to drive real OS input.");
            return;
        }

        WpfTestApplication.Run(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), $"notes-resize-real-{Guid.NewGuid():N}");
            var assets = Path.Combine(root, "notes-assets");
            Directory.CreateDirectory(assets);
            var name = $"{Guid.NewGuid():N}.png";
            File.WriteAllBytes(Path.Combine(assets, name), NotesMemoryProbeTests.Png(1600, 900, 3));
            var image = new ImageNoteBlock { AssetFileName = name, NaturalWidth = 1600, NaturalHeight = 900 };
            image.SetChosenWidth(150, 0.42); // a size chosen earlier: 42% of the page
            var note = new NoteDocument
            {
                Id = Guid.NewGuid(), Title = "Resize", HasManualTitle = true,
                Blocks = new ObservableCollection<NoteBlock>([
                    new TextNoteBlock { Text = string.Join("\n", Enumerable.Range(1, 9).Select(line => $"Line {line} of text above the picture")) },
                    image,
                    // Text below too, so every case's scroll position exists; at the end of the note,
                    // only a short line.
                    new TextNoteBlock { Text = motion == "diagonalAtTheEnd" ? "After"
                        : string.Join("\n", Enumerable.Range(1, 9).Select(line => $"Line {line} of text below the picture")) },
                ]),
            };
            var vm = new NotesToolViewModel(new PdfReader.MemoryNotesStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
                TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(assets));
            vm.InitializeAsync().GetAwaiter().GetResult();
            vm.UiFlowDirection = interfaceDirection;
            var view = new NotesToolView { DataContext = vm, FlowDirection = interfaceDirection };
            var window = new Window { Content = view, Width = 420, Height = 360, Left = 140, Top = 140,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, Topmost = true };
            var run = new NoteRichTextRealInputTests.Run(window, output);
            try
            {
                window.Show();
                run.Pump(400);
                Assert.True(run.EnsureForeground(), "the test window could not take the foreground");
                var scroll = (ScrollViewer)view.FindName("NotePageScrollViewer");
                var surface = Descendants(view).OfType<Border>().Single(border => border.Name == "ImageSelectionSurface");
                // A bottom corner: the picture's bottom near the bottom of the page's view, as in the
                // recording. A top corner: the picture a little below the top of the view.
                var top = surface.TransformToAncestor(scroll).Transform(new Point()).Y + scroll.VerticalOffset;
                // At the end: the page scrolled to the end of the note (as the End key does).
                var bottomCorner = outY > 0;
                var atTheEnd = motion == "diagonalAtTheEnd";
                var requested = Math.Max(0, bottomCorner ? top + surface.ActualHeight - scroll.ViewportHeight + 34 : top - 70);
                if (atTheEnd) scroll.ScrollToEnd(); else scroll.ScrollToVerticalOffset(requested);
                run.Pump(300);
                run.Check("the page is where the case needs it",
                    atTheEnd ? scroll.VerticalOffset > 0 && Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1 : Math.Abs(scroll.VerticalOffset - requested) < 1,
                    $"{scroll.VerticalOffset:0} of {scroll.ScrollableHeight:0}, asked {requested:0}");
                run.ClickElement(surface);
                run.Check("a click selects the picture", ReferenceEquals(vm.SelectedImageBlock, image), vm.SelectedImageBlock?.DisplayTitle);
                var thumb = Descendants(view).OfType<Thumb>().Single(candidate => candidate.Name == corner);
                run.Check("its corner handle shows", thumb.IsVisible, thumb.Visibility);

                var picture = Descendants(view).OfType<System.Windows.Controls.Image>().Single(candidate => candidate.Name == "NoteImage");
                var before = picture.ActualWidth;
                var saved = (image.DisplayWidth, image.WidthFraction);
                var offset = scroll.VerticalOffset;
                // Out for 40 steps, then back to 15 steps past the start: along the corner's diagonal; out
                // sideways while the hand drifts the other way vertically (the recording's case near the
                // bottom); or a bottom corner pulled straight down, past the bottom of the page's view.
                Vector At(int step) => motion switch
                {
                    "sidewaysDriftingUp" => new Vector(outX * step * 2, -outY * step * 0.6),
                    "downPastTheViewport" => new Vector(0, outY * step * 1.5),
                    _ => new Vector(outX * step * 2, outY * step * 2 * 9 / 16.0),
                };
                var steps = Enumerable.Range(1, 40).Concat(Enumerable.Range(0, 55).Select(index => 39 - index)).Select(At).ToList();
                // Real input is only sent inside the test window: the whole path is scaled to fit in it
                // (screen pixels, whatever the display scale), keeping its shape.
                var start = thumb.PointToScreen(new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2));
                var (low, high) = (window.PointToScreen(new Point(10, 10)), window.PointToScreen(new Point(window.ActualWidth - 10, window.ActualHeight - 10)));
                var fit = steps.Select(vector => Math.Min(
                        vector.X > 0 ? (high.X - start.X) / vector.X : vector.X < 0 ? (low.X - start.X) / vector.X : 1,
                        vector.Y > 0 ? (high.Y - start.Y) / vector.Y : vector.Y < 0 ? (low.Y - start.Y) / vector.Y : 1))
                    .Prepend(1).Min();
                steps = steps.Select(vector => vector * Math.Max(0.2, fit)).ToList();
                if (motion == "downPastTheViewport")
                {
                    var viewBottom = scroll.PointToScreen(new Point(0, scroll.ViewportHeight)).Y;
                    run.Check("the pointer goes past the bottom of the page's view", start.Y + steps.Max(vector => vector.Y) > viewBottom + 4,
                        $"{start.Y + steps.Max(vector => vector.Y):0} past {viewBottom:0}");
                }
                var widths = new List<double>();
                var offsets = new List<double>();
                run.DragPath(thumb, new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), steps, _ =>
                {
                    widths.Add(image.LayoutWidth);
                    offsets.Add(scroll.VerticalOffset);
                });
                output.WriteLine($"{corner} {interfaceDirection} {motion}: widths {string.Join(" ", widths.Select(width => width.ToString("0")))}");
                output.WriteLine($"offsets {string.Join(" ", offsets.Select(value => value.ToString("0")))}");

                // Each 2-pixel step moves a centred picture's width by about 4: never a jump.
                var biggestStep = widths.Zip(widths.Skip(1), (a, b) => Math.Abs(b - a)).DefaultIfEmpty(0).Max();
                run.Check("the size follows the pointer without jumps", widths.Count == steps.Count && biggestStep <= 12, $"largest step {biggestStep:0.0}");
                var peak = widths.Take(40).DefaultIfEmpty(before).Max();
                run.Check("dragging out grows it", peak >= before + (motion == "diagonal" ? 60 : 30), $"{before:0} → {peak:0}");
                var flips = widths.Take(40).Zip(widths.Skip(1).Take(39), (a, b) => Math.Sign(Math.Round(b - a, 1))).Where(sign => sign != 0).ToList();
                run.Check("going out it only grows (no oscillation)", flips.All(sign => sign > 0), string.Join("", flips.Select(sign => sign > 0 ? '+' : '-')));
                run.Check("going back it shrinks below where it started", widths[^1] < before - 10, $"{before:0} → {widths[^1]:0}");
                // At the end of the note, a picture shrunk below its first size leaves the page shorter
                // than it was: the page can only follow it back down (nothing is left below to show).
                // It never moves while the picture grows.
                run.Check("the page does not scroll under the pointer",
                    atTheEnd ? offsets.Take(40).All(value => Math.Abs(value - offset) < 1) && offsets.All(value => value < offset + 1)
                        : offsets.All(value => Math.Abs(value - offset) < 1),
                    $"{offset:0} → {offsets.Min():0}..{offsets.Max():0}");
                run.Check("the drag is committed", Math.Abs(image.DisplayWidth - widths[^1]) < 1 && image.PreviewWidth is null, $"{image.DisplayWidth:0}");
                run.Check("the aspect ratio is kept", Math.Abs(image.LayoutWidth / image.LayoutHeight - 16 / 9.0) < 0.01, image.LayoutWidth / image.LayoutHeight);
                run.Check("the handle released the mouse", Mouse.Captured is null, Mouse.Captured);
                var undo = vm.UndoDocumentOperationAsync();
                while (!undo.IsCompleted) run.Pump(20);
                run.Check("one undo step brings the size back", (vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().DisplayWidth, vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().WidthFraction) == saved,
                    vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().DisplayWidth);
            }
            finally
            {
                window.Close();
                try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

            output.WriteLine(string.Join(Environment.NewLine, run.Results));
            Assert.False(run.Aborted, "real input stopped: " + string.Join("; ", run.Results.Where(line => line.StartsWith("ABORTED", StringComparison.Ordinal))));
            Assert.DoesNotContain(run.Results, line => line.StartsWith("FAIL", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(90));
    }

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
