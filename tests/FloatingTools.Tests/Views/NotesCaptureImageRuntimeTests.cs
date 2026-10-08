using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Views;

/// <summary>Notes "Capture image" in the real view: focus, reading position, and I1 behavior.</summary>
public sealed class NotesCaptureImageRuntimeTests
{
    [Fact]
    public void CaptureBelowTheViewport_SelectsRevealsMinimallyAndUndoesAsOneStep()
        => Run(f =>
        {
            f.Editor.Focus();
            f.Editor.CaretIndex = 5;
            f.Drain();
            var before = f.Scroll.VerticalOffset;

            var image = f.Capture(new NotesImageInsertionTarget.Boundary(null));

            Assert.NotNull(image);
            Assert.Same(image, f.Vm.SelectedImageBlock);
            // Notes itself holds focus (not a text editor), so Delete/Cut/Ctrl+Z are structural.
            Assert.Same(f.View, FocusManager.GetFocusedElement(f.Window));
            // Revealed minimally: the new block's bottom meets the viewport bottom.
            var bounds = f.Bounds(image!);
            Assert.True(f.Scroll.VerticalOffset > before + 100);
            Assert.InRange(bounds.Bottom, f.Scroll.ViewportHeight - 2, f.Scroll.ViewportHeight + 1);

            Assert.Equal(NotesHistoryAction.DocumentUndo, f.View.ResolveHistoryShortcut(Key.Z, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentUndo).GetAwaiter().GetResult(); f.Drain();
            Assert.Empty(f.Vm.ActiveBlocks.OfType<ImageNoteBlock>());
            Assert.Equal(NotesHistoryAction.DocumentRedo, f.View.ResolveHistoryShortcut(Key.Y, ModifierKeys.Control));
            f.View.ExecuteDocumentHistoryAsync(NotesHistoryAction.DocumentRedo).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(image!.Id, f.Vm.ActiveBlocks.OfType<ImageNoteBlock>().Single().Id);
        });

    [Fact]
    public void CaptureAtAVisibleCaret_KeepsTheReadingPosition()
        => Run(f =>
        {
            f.Scroll.ScrollToVerticalOffset(200); f.Drain();
            var offset = f.Scroll.VerticalOffset;
            var caret = f.Editor.GetCharacterIndexFromPoint(
                f.Scroll.TranslatePoint(new Point(40, 60), f.Editor), true);
            f.Editor.Focus();
            f.Editor.CaretIndex = caret;
            f.Drain();
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);

            var image = f.Capture(new NotesImageInsertionTarget.Text(f.Text, caret, 0));

            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.InRange(f.Bounds(image!).Top, 0, f.Scroll.ViewportHeight);
        });

    [Theory]
    [InlineData("cancel")]
    [InlineData("failure")]
    public void UnsuccessfulCapture_KeepsFocusCaretAndReadingPosition(string outcome)
        => Run(f =>
        {
            f.Scroll.ScrollToVerticalOffset(150); f.Drain();
            var caret = f.Editor.GetCharacterIndexFromPoint(
                f.Scroll.TranslatePoint(new Point(40, 60), f.Editor), true);
            f.Editor.Focus();
            f.Editor.CaretIndex = caret;
            f.Drain();
            var offset = f.Scroll.VerticalOffset;
            // Logical focus is what the restored panel hands back to the keyboard; keyboard
            // focus itself also depends on whether this off-screen test window is active.
            Assert.Same(f.Editor, FocusManager.GetFocusedElement(f.Window));
            f.CaptureService.Next = outcome == "cancel"
                ? ScreenImageCaptureResult.Cancelled
                : ScreenImageCaptureResult.Failed;

            Assert.Null(f.Capture(new NotesImageInsertionTarget.Text(f.Text, caret, 0)));

            Assert.Equal(1, f.CaptureService.Calls);
            Assert.Same(f.Editor, FocusManager.GetFocusedElement(f.Window));
            Assert.Equal(caret, f.Editor.CaretIndex);
            Assert.Equal(0, f.Editor.SelectionLength);
            Assert.Equal(offset, f.Scroll.VerticalOffset, 1);
            Assert.Equal([f.Text], f.Vm.ActiveBlocks);
            Assert.False(f.Vm.CanUndoDocumentOperation);
        });

    [Fact]
    public void CapturedScreenshot_IsAnOrdinaryImageBlockInTheView()
        => Run(f =>
        {
            var image = f.Capture(new NotesImageInsertionTarget.Boundary(f.Text))!;

            Assert.Equal("Screenshot", f.Element<TextBlock>("ImageDisplayTitle", image).Text);
            Assert.Equal(Visibility.Visible, f.Element<Thumb>("ImageResizeThumb", image).Visibility);

            var toggle = f.Element<ToggleButton>("ImageDisclosure", image);
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); f.Drain();
            Assert.True(image.IsCollapsed);
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); f.Drain();
            Assert.False(image.IsCollapsed);

            // Rename opens on the screenshot title (keyboard commit/cancel is covered by the
            // I1 rename tests and depends on this off-screen window keeping activation).
            f.View.BeginImageRename(image); f.Drain();
            Assert.True(image.IsRenamingTitle);
            Assert.Equal("Screenshot", f.Element<TextBox>("ImageTitleEditor", image).Text);
            f.View.CancelImageRename(); f.Drain();
            f.Vm.RenameImageAsync(image, "Login dialog").GetAwaiter().GetResult(); f.Drain();
            Assert.Equal("Login dialog", f.Element<TextBlock>("ImageDisplayTitle", image).Text);

            f.Vm.ResizeImage(image, 80, 300);
            f.Vm.CommitImageResizeAsync(image, 80, 300).GetAwaiter().GetResult(); f.Drain();
            Assert.Equal(80, image.DisplayWidth, 1);
            Assert.True(f.Vm.CanUndoDocumentOperation);
        });

    private static void Run(Action<Fixture> test) => WpfTestApplication.Run(() =>
    {
        using var fixture = new Fixture();
        test(fixture);
    });

    private sealed class Fixture : IDisposable
    {
        private readonly string _assets = Path.Combine(Path.GetTempPath(), $"notes-capture-ui-{Guid.NewGuid():N}");

        internal Fixture()
        {
            var note = new NoteDocument
            {
                Title = "Capture note",
                Blocks = new ObservableCollection<NoteBlock>([Text])
            };
            Vm = new NotesToolViewModel(new Store(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
                TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(_assets),
                screenImageCaptureService: CaptureService);
            Vm.InitializeAsync().GetAwaiter().GetResult();
            View = new NotesToolView { DataContext = Vm };
            Window = new Window { Content = View, Width = 340, Height = 330, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Window.Activate();
            Drain();
        }

        internal TextNoteBlock Text { get; } = new() { Text = string.Join("\n", Enumerable.Repeat("Reading text", 60)) };
        internal FakeCapture CaptureService { get; } = new();
        internal NotesToolViewModel Vm { get; }
        internal NotesToolView View { get; }
        internal Window Window { get; }
        internal ScrollViewer Scroll => (ScrollViewer)View.FindName("NotePageScrollViewer");
        internal TextBox Editor => Descendants(View).OfType<TextBox>()
            .First(box => box.Name == "TextBlockEditor" && ReferenceEquals(box.DataContext, Text));

        internal ImageNoteBlock? Capture(NotesImageInsertionTarget target)
        {
            var task = View.CaptureImageAsync(target);
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            _ = task.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false)), TaskScheduler.Default);
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timeout.Tick += (_, _) => frame.Continue = false;
            timeout.Start();
            Dispatcher.PushFrame(frame);
            timeout.Stop();
            Assert.True(task.IsCompleted);
            Drain();
            return task.Result;
        }

        internal Rect Bounds(NoteBlock block)
        {
            var items = (ItemsControl)View.FindName("NoteBlocksItemsControl");
            var container = (FrameworkElement)items.ItemContainerGenerator.ContainerFromItem(block);
            return container.TransformToAncestor(Scroll).TransformBounds(new Rect(container.RenderSize));
        }

        internal T Element<T>(string name, ImageNoteBlock image) where T : FrameworkElement =>
            Descendants(View).OfType<T>().Single(element => element.Name == name && ReferenceEquals(element.DataContext, image));

        internal void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            Window.UpdateLayout();
        }

        public void Dispose()
        {
            Window.Close();
            if (Directory.Exists(_assets)) Directory.Delete(_assets, recursive: true);
        }
    }

    internal sealed class FakeCapture : IScreenImageCaptureService
    {
        public Func<ScreenImageCaptureResult> Next { get; set; } = () =>
            ScreenImageCaptureResult.Captured(new CapturedScreenImage(NotesCaptureImageTests.Bmp(120, 60)));
        public int Calls { get; private set; }

        public Task<ScreenImageCaptureResult> CaptureImageAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Next());
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class Store(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
