using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

[Collection(WpfResourceCollection.Name)]
public sealed class NotesScrollPositionRuntimeTests
{
    private static readonly string LongText = string.Join(" ",
        Enumerable.Range(0, 140).Select(i =>
            $"Paragraph {i}: a long English line with Hebrew עברית and enough words to wrap twice in the narrow panel."));

    [Theory]
    [InlineData(340, 620)]
    [InlineData(620, 340)]
    public void Resize_PreservesTopVisibleTextCharacter(int fromWidth, int toWidth) =>
        Run([new TextNoteBlock { Text = LongText }], fromWidth, (view, window, _, viewer) =>
        {
            viewer.ScrollToVerticalOffset(1400);
            Drain();
            var editor = GetEditor(view);
            var (index, y) = TopVisibleCharacter(editor, viewer);

            view.CaptureLayoutChange();
            window.Width = toWidth;
            view.RestoreLayoutChange();
            Drain();

            var actualY = CharacterViewportY(editor, viewer, index);
            Assert.InRange(Math.Abs(actualY - y), 0, 2);
            Assert.True(viewer.VerticalOffset > 0);
        });

    [Fact]
    public void ImageAboveReadingPlace_ReflowsWithoutLosingTextAnchor() =>
        Run([new ImageNoteBlock
            {
                NaturalWidth = 700, NaturalHeight = 700, DisplayWidth = 700
            }, new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            viewer.ScrollToVerticalOffset(1200);
            Drain();
            var editor = GetEditor(view);
            var (index, y) = TopVisibleCharacter(editor, viewer);
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            Drain();
            Assert.InRange(Math.Abs(CharacterViewportY(editor, viewer, index) - y), 0, 2);
        });

    [Fact]
    public void ImageAtViewportTop_PreservesFractionThroughResize() =>
        Run([new TextNoteBlock { Text = "Introduction" }, new ImageNoteBlock
            {
                NaturalWidth = 700, NaturalHeight = 1400, DisplayWidth = 700
            }, new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            var image = Descendants(view).OfType<Image>().Single();
            var imageTop = image.TranslatePoint(new Point(), viewer).Y + viewer.VerticalOffset;
            viewer.ScrollToVerticalOffset(imageTop + image.ActualHeight * 0.35);
            Drain();
            var before = ImageFraction(image, viewer);
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            Drain();
            Assert.InRange(Math.Abs(ImageFraction(image, viewer) - before), 0, 0.02);
        });

    [Fact]
    public void NoteSwitchDuringPendingRestore_CancelsOldAnchorAndStartsAtTop() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, window, vm, viewer) =>
        {
            var first = vm.ActiveNote!;
            var second = CreateNote("Another note", new TextNoteBlock { Text = LongText });
            vm.Notes.Add(second);
            viewer.ScrollToVerticalOffset(1500);
            Drain();
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            vm.SelectNoteCommand.ExecuteAsync(second).GetAwaiter().GetResult();
            Drain();
            Assert.Equal(0, viewer.VerticalOffset, 2);
            vm.SelectNoteCommand.ExecuteAsync(first).GetAwaiter().GetResult();
            Drain();
            Assert.Equal(0, viewer.VerticalOffset, 2);
        });

    [Fact]
    public void NewAndReplacementNotes_StartAtTopEvenAfterReadingDeepInPreviousNote() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, _, vm, viewer) =>
        {
            var original = vm.ActiveNote!;
            viewer.ScrollToVerticalOffset(1300);
            Drain();
            view.CaptureLayoutChange();
            vm.NewNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Drain();
            Assert.Equal(0, viewer.VerticalOffset, 2);
            Assert.False(view.HasPendingScrollRestore);

            vm.SelectNoteCommand.ExecuteAsync(original).GetAwaiter().GetResult();
            Drain();
            Assert.Equal(0, viewer.VerticalOffset, 2);
            viewer.ScrollToVerticalOffset(900);
            Drain();
            vm.DeleteNoteCommand.ExecuteAsync(original).GetAwaiter().GetResult();
            Drain();
            Assert.Equal(0, viewer.VerticalOffset, 2);
            Assert.False(view.HasPendingScrollRestore);
        });

    [Fact]
    public void UserWheelDuringPendingRestore_CancelsRestore() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            viewer.ScrollToVerticalOffset(1200);
            Drain();
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            Assert.True(view.HasPendingScrollRestore);
            var delivered = 0;
            viewer.AddHandler(UIElement.PreviewMouseWheelEvent,
                new MouseWheelEventHandler((_, _) => delivered++), true);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, -120)
            {
                RoutedEvent = UIElement.PreviewMouseWheelEvent,
                Handled = true // A child may have already handled the wheel.
            };
            viewer.RaiseEvent(wheel);
            Assert.True(delivered > 0, "Synthetic wheel did not reach WPF's routed event pipeline.");
            Assert.False(view.HasPendingScrollRestore);
            viewer.ScrollToVerticalOffset(500);
            Drain();
            Assert.Equal(500, viewer.VerticalOffset, 2);
        });

    [Fact]
    public void TwoRapidWidthChanges_DoNotApplyAnOlderRestoreLater() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            viewer.ScrollToVerticalOffset(1200);
            Drain();
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            view.CaptureLayoutChange();
            window.Width = 340;
            view.RestoreLayoutChange();
            Drain();
            var finalOffset = viewer.VerticalOffset;
            Drain();
            Assert.Equal(finalOffset, viewer.VerticalOffset, 2);
            Assert.False(view.HasPendingScrollRestore);
        });

    [Fact]
    public void ReadingWithoutEditorFocus_ResizeDoesNotStealFocus() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            Keyboard.ClearFocus();
            viewer.ScrollToVerticalOffset(1100);
            Drain();
            var editor = GetEditor(view);
            Assert.False(editor.IsKeyboardFocusWithin);
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            Drain();
            Assert.False(editor.IsKeyboardFocusWithin);
            Assert.True(viewer.VerticalOffset > 0);
        });

    [Fact]
    public void FocusedCaret_ResizeKeepsCaretIndexFocusAndVisibility() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            var editor = GetEditor(view);
            viewer.ScrollToVerticalOffset(1200);
            Drain();
            var (index, _) = TopVisibleCharacter(editor, viewer);
            editor.Focus();
            editor.CaretIndex = index + 10;
            Drain();
            Assert.True(editor.IsKeyboardFocusWithin);
            var caretIndex = editor.CaretIndex;
            view.CaptureLayoutChange();
            window.Width = 620;
            view.RestoreLayoutChange();
            Drain();
            Assert.True(editor.IsKeyboardFocusWithin);
            Assert.Equal(caretIndex, editor.CaretIndex);
            var caret = editor.GetRectFromCharacterIndex(caretIndex, true);
            var caretY = editor.TranslatePoint(new Point(0, caret.Top), viewer).Y;
            Assert.True(caretY + caret.Height > 0);
            Assert.True(caretY < viewer.ViewportHeight);
        });

    [Fact]
    public void ReopeningSameNote_DoesNotFocusEndOrMoveReadingPosition() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, window, _, viewer) =>
        {
            viewer.ScrollToVerticalOffset(1100);
            Drain();
            var offset = viewer.VerticalOffset;
            var editor = GetEditor(view);
            var caret = editor.CaretIndex;
            window.Hide();
            window.Show();
            Drain();
            Assert.Equal(offset, viewer.VerticalOffset, 2);
            Assert.Equal(caret, editor.CaretIndex);
        });

    [Fact]
    public void OrdinaryTextEdit_DoesNotStartPositionRestore() =>
        Run([new TextNoteBlock { Text = LongText }], 340, (view, _, _, viewer) =>
        {
            viewer.ScrollToVerticalOffset(1000);
            Drain();
            var editor = GetEditor(view);
            editor.Text += " More text";
            Drain();
            Assert.True(viewer.VerticalOffset > 0);
            Assert.False(view.HasPendingScrollRestore);
        });

    private static void Run(IEnumerable<NoteBlock> blocks, double width,
        Action<NotesToolView, Window, NotesToolViewModel, ScrollViewer> assertion) =>
        WpfTestApplication.Run(() =>
        {
            var imagePath = Path.Combine(Path.GetTempPath(), $"notes-scroll-{Guid.NewGuid():N}.png");
            File.WriteAllBytes(imagePath, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScL/nwAAAABJRU5ErkJggg=="));
            var materializedBlocks = blocks.ToArray();
            foreach (var image in materializedBlocks.OfType<ImageNoteBlock>())
                image.AssetFileName = imagePath;
            var note = CreateNote("Reading", materializedBlocks);
            var vm = new NotesToolViewModel(new MemoryStore(new NotesStorageState
                { Notes = [note], LastOpenedNoteId = note.Id }), TimeSpan.Zero,
                imageStore: new PassThroughImageStore());
            vm.InitializeAsync().GetAwaiter().GetResult();
            var view = new NotesToolView { DataContext = vm };
            var window = new Window
            {
                Content = view, Width = width, Height = 330,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                ShowActivated = false, Left = -10000, Top = -10000
            };
            try
            {
                window.Show();
                Drain();
                var viewer = Descendants(view).OfType<ScrollViewer>()
                    .Single(item => item.Name == "NotePageScrollViewer");
                Assert.True(viewer.ScrollableHeight > 0);
                assertion(view, window, vm, viewer);
            }
            finally
            {
                window.Close();
                File.Delete(imagePath);
            }
        });

    private static NoteDocument CreateNote(string title, params NoteBlock[] blocks) => new()
    {
        Id = Guid.NewGuid(), Title = title,
        Blocks = new ObservableCollection<NoteBlock>(blocks),
        CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
    };

    private static (int Index, double Y) TopVisibleCharacter(TextBox editor, ScrollViewer viewer)
    {
        var point = viewer.TranslatePoint(new Point(18, 1), editor);
        var index = editor.GetCharacterIndexFromPoint(point, true);
        var line = editor.GetLineIndexFromCharacterIndex(index);
        index = editor.GetCharacterIndexFromLineIndex(line);
        return (index, CharacterViewportY(editor, viewer, index));
    }

    private static double CharacterViewportY(TextBox editor, ScrollViewer viewer, int index) =>
        editor.TranslatePoint(new Point(0,
            editor.GetRectFromCharacterIndex(index, true).Top), viewer).Y;

    private static double ImageFraction(Image image, ScrollViewer viewer) =>
        -image.TranslatePoint(new Point(), viewer).Y / image.ActualHeight;

    private static NoteDirectionalTextBox GetEditor(NotesToolView view) =>
        Descendants(view).OfType<NoteDirectionalTextBox>()
            .Single(item => item.Name == "TextBlockEditor");

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(
        DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState value,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class PassThroughImageStore : INotesImageStore
    {
        public string GetAbsolutePath(string assetFileName) => assetFileName;
        public Task<ManagedNoteImage> ImportPngAsync(byte[] pngBytes,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ManagedNoteImage> ImportFileAsync(string sourcePath,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string assetFileName,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
