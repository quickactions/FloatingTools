using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.ViewModels;

/// <summary>Notes "Capture image": a screen capture becomes an ordinary image block.</summary>
public sealed class NotesCaptureImageTests : IDisposable
{
    private readonly string _assets = Path.Combine(Path.GetTempPath(), $"notes-capture-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_assets)) Directory.Delete(_assets, recursive: true);
    }

    [Fact]
    public async Task ZoneBetweenBlocks_InsertsExactlyAtThatBoundary()
    {
        var first = new TextNoteBlock { Text = "first" };
        var existing = new ImageNoteBlock { AssetFileName = "existing.png" };
        var last = new TextNoteBlock { Text = "last", PreserveBoundaryBefore = true };
        var (vm, _, _) = await CreateAsync(first, existing, last);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(existing), 400);

        Assert.NotNull(image);
        Assert.Equal([first, image, existing, last], vm.ActiveBlocks);
    }

    [Fact]
    public async Task ZoneAtTheBeginning_InsertsFirst()
    {
        var first = new TextNoteBlock { Text = "first" };
        var (vm, _, _) = await CreateAsync(first);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(first), 400);

        Assert.Equal([image!, first], vm.ActiveBlocks);
    }

    [Fact]
    public async Task TrailingZone_AppendsAtTheEnd()
    {
        var first = new TextNoteBlock { Text = "first" };
        var link = new LinkListNoteBlock();
        var (vm, _, _) = await CreateAsync(first, link);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);

        Assert.Same(image, vm.ActiveBlocks.OfType<ImageNoteBlock>().Single());
        Assert.Equal(2, vm.ActiveBlocks.IndexOf(image!));
    }

    [Fact]
    public async Task CaretInText_SplitsLikePasteAndIsOneUndoableStep()
    {
        var text = new TextNoteBlock { Text = "hello world" };
        var (vm, _, _) = await CreateAsync(text);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Text(text, 6, 0), 400);

        Assert.Equal(["hello ", "world"], vm.ActiveBlocks.OfType<TextNoteBlock>().Select(block => block.Text));
        Assert.Equal(1, vm.ActiveBlocks.IndexOf(image!));
        Assert.True(vm.CanUndoDocumentOperation);

        await vm.UndoDocumentOperationAsync();
        Assert.Equal("hello world", vm.ActiveBlocks.OfType<TextNoteBlock>().Single().Text);
        Assert.Empty(vm.ActiveBlocks.OfType<ImageNoteBlock>());
        Assert.False(vm.CanUndoDocumentOperation);
        // Undo keeps the asset: redo still needs it.
        Assert.True(File.Exists(image!.AssetPath));

        await vm.RedoDocumentOperationAsync();
        var restored = vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
        Assert.Equal((image.Id, image.AssetFileName, "Screenshot"),
            (restored.Id, restored.AssetFileName, restored.Title));
        Assert.Equal(1, vm.ActiveBlocks.IndexOf(restored));
        Assert.Equal(["hello ", "world"], vm.ActiveBlocks.OfType<TextNoteBlock>().Select(block => block.Text));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(11, 0)]
    [InlineData(6, 5)]
    [InlineData(2, 3)]
    [InlineData(0, 11)]
    public async Task TextTarget_UsesExactlyTheClipboardImageSplit(int start, int length)
    {
        var captured = new TextNoteBlock { Text = "hello\nworld" };
        var pasted = new TextNoteBlock { Text = "hello\nworld" };
        var (capture, _, _) = await CreateAsync(captured);
        var (paste, _, _) = await CreateAsync(pasted);

        await capture.CaptureImageAsync(new NotesImageInsertionTarget.Text(captured, start, length), 400);
        await paste.InsertClipboardImageAsync(pasted, start, length, Png(4, 4), 400);

        Assert.Equal(Shape(paste.ActiveBlocks), Shape(capture.ActiveBlocks));
    }

    [Fact]
    public async Task AfterSelectedCollapsedImage_InsertsAfterWithoutExpandingIt()
    {
        var text = new TextNoteBlock { Text = "text" };
        var selected = new ImageNoteBlock { AssetFileName = "selected.png", IsCollapsed = true };
        var tail = new TextNoteBlock { Text = "tail", PreserveBoundaryBefore = true };
        var (vm, _, _) = await CreateAsync(text, selected, tail);
        vm.SelectImage(selected);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.AfterBlock(selected), 400);

        Assert.Equal([text, selected, image!, tail], vm.ActiveBlocks);
        Assert.True(selected.IsCollapsed);
        Assert.False(image!.IsCollapsed);
        Assert.Same(image, vm.SelectedImageBlock);
    }

    [Fact]
    public async Task AfterLinkBlock_InsertsAfterIt()
    {
        var link = new LinkListNoteBlock();
        var text = new TextNoteBlock { Text = "after", PreserveBoundaryBefore = true };
        var (vm, _, _) = await CreateAsync(link, text);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.AfterBlock(link), 400);

        Assert.Equal([link, image!, text], vm.ActiveBlocks);
    }

    [Fact]
    public async Task Titles_FollowTheScreenshotNumberingPolicy()
    {
        var text = new TextNoteBlock { Text = "text" };
        var (vm, _, _) = await CreateAsync(text);
        var end = new NotesImageInsertionTarget.Boundary(null);

        var first = await vm.CaptureImageAsync(end, 400);
        var second = await vm.CaptureImageAsync(end, 400);
        var third = await vm.CaptureImageAsync(end, 400);
        Assert.Equal(["Screenshot", "Screenshot 2", "Screenshot 3"],
            new[] { first!, second!, third! }.Select(image => image.DisplayTitle));

        // ImageTitlePolicy fills the lowest free number: a renamed or deleted
        // screenshot frees its number for the next capture.
        await vm.RenameImageAsync(second!, "Diagram");
        Assert.Equal("Screenshot 2", (await vm.CaptureImageAsync(end, 400))!.Title);
        vm.SelectImage(first);
        await vm.DeleteSelectedImageAsync();
        Assert.Equal("Screenshot", (await vm.CaptureImageAsync(end, 400))!.Title);
    }

    [Fact]
    public async Task CapturedPixels_BecomeALosslessPngInTheNotesAssetStore()
    {
        var text = new TextNoteBlock { Text = "text" };
        var (vm, _, capture) = await CreateAsync(text);
        capture.Next = () => ScreenImageCaptureResult.Captured(new CapturedScreenImage(Bmp(37, 23, seed: 7)));

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);

        Assert.Equal((37, 23, 37), (image!.NaturalWidth, image.NaturalHeight, image.DisplayWidth));
        Assert.Equal(_assets, Path.GetDirectoryName(image.AssetPath));
        Assert.EndsWith(".png", image.AssetFileName, StringComparison.Ordinal);
        Assert.DoesNotContain(image.AssetFileName, image.DisplayTitle, StringComparison.OrdinalIgnoreCase);
        var bytes = await File.ReadAllBytesAsync(image.AssetPath);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], bytes[..4]);
        var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(Pixels(Bmp(37, 23, seed: 7)), Pixels(bytes));
        Assert.Equal((37, 23), (frame.PixelWidth, frame.PixelHeight));
        Assert.True(capture.LastResultDisposed);
    }

    [Fact]
    public async Task CaptureThenEarlierStructuralEdit_UndoRemovesOnlyTheCapture()
    {
        var text = new TextNoteBlock { Text = "text" };
        var (vm, _, _) = await CreateAsync(text);
        var added = await vm.InsertTextBlockBeforeAsync(null);

        await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);
        await vm.UndoDocumentOperationAsync();

        Assert.Empty(vm.ActiveBlocks.OfType<ImageNoteBlock>());
        // Structural undo restores snapshots, so compare block identity by Id.
        Assert.Contains(vm.ActiveBlocks, block => block.Id == added!.Id);
        Assert.True(vm.CanUndoDocumentOperation);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("failure")]
    [InlineData("empty-pixels")]
    public async Task UnsuccessfulCapture_InsertsSavesAndRecordsNothing(string outcome)
    {
        var text = new TextNoteBlock { Text = "hello world" };
        var (vm, store, capture) = await CreateAsync(text);
        var saves = store.SaveCount;
        capture.Next = outcome switch
        {
            "cancel" => ScreenImageCaptureResult.Cancelled,
            "failure" => ScreenImageCaptureResult.Failed,
            _ => () => ScreenImageCaptureResult.Captured(new CapturedScreenImage([1, 2, 3]))
        };

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Text(text, 6, 0), 400);

        Assert.Equal(1, capture.Calls);
        Assert.Null(image);
        Assert.Equal([text], vm.ActiveBlocks);
        Assert.Equal("hello world", text.Text);
        Assert.False(vm.CanUndoDocumentOperation);
        Assert.Equal(saves, store.SaveCount);
        Assert.False(Directory.Exists(_assets) && Directory.EnumerateFiles(_assets).Any());
        Assert.False(vm.IsCapturingImage);
    }

    [Fact]
    public async Task AssetWriteFailure_LeavesNoBlockAndNoHistory()
    {
        var text = new TextNoteBlock { Text = "text" };
        var (vm, _, _) = await CreateAsync(text, imageStore: new FailingImageStore());

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);

        Assert.Null(image);
        Assert.Equal([text], vm.ActiveBlocks);
        Assert.False(vm.CanUndoDocumentOperation);
    }

    [Fact]
    public async Task TargetRemovedWhileCapturing_DeletesTheWrittenAssetAndInsertsNothing()
    {
        var text = new TextNoteBlock { Text = "text" };
        var link = new LinkListNoteBlock();
        var (vm, _, capture) = await CreateAsync(text, link);
        capture.During = () => vm.ActiveBlocks.Remove(link);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.AfterBlock(link), 400);

        Assert.Null(image);
        Assert.Empty(vm.ActiveBlocks.OfType<ImageNoteBlock>());
        Assert.False(vm.CanUndoDocumentOperation);
        Assert.Empty(Directory.EnumerateFiles(_assets));
    }

    [Fact]
    public async Task NoteSwitchedWhileCapturing_InsertsIntoNeitherNote()
    {
        var text = new TextNoteBlock { Text = "first" };
        var (vm, _, capture) = await CreateAsync(text);
        var original = vm.ActiveNote!;
        capture.During = () => vm.NewNoteCommand.Execute(null);

        var image = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);

        Assert.Null(image);
        Assert.NotSame(original, vm.ActiveNote);
        Assert.Empty(original.Blocks.OfType<ImageNoteBlock>());
        Assert.Empty(vm.ActiveBlocks.OfType<ImageNoteBlock>());
        Assert.False(Directory.Exists(_assets) && Directory.EnumerateFiles(_assets).Any());
    }

    [Fact]
    public async Task SecondCaptureWhileOneIsOpen_DoesNotStartAnotherSession()
    {
        var text = new TextNoteBlock { Text = "text" };
        var (vm, _, capture) = await CreateAsync(text);
        var gate = new TaskCompletionSource();
        capture.Gate = gate.Task;

        var first = vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);
        Assert.True(vm.IsCapturingImage);
        Assert.Null(await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400));
        gate.SetResult();
        Assert.NotNull(await first);
        Assert.Equal(1, capture.Calls);
        Assert.False(vm.IsCapturingImage);
    }

    [Fact]
    public async Task CapturedImage_IsSearchableExportedAndInTheGalleryEvenCollapsed()
    {
        var text = new TextNoteBlock { Text = "text" };
        var (vm, _, _) = await CreateAsync(text);
        var first = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(text), 400);
        var second = await vm.CaptureImageAsync(new NotesImageInsertionTarget.Boundary(null), 400);
        await vm.ToggleImageCollapsedAsync(first!);

        vm.SearchQuery = "screenshot 2";
        Assert.Contains(vm.ActiveNote!, vm.FilteredNotes);
        var gallery = ImageViewerItem.Snapshot(vm.ActiveNote!);
        Assert.Equal([(first!.Id, "Screenshot"), (second!.Id, "Screenshot 2")],
            gallery.Select(item => (item.BlockId, item.DisplayTitle)));
        var export = NoteMarkdownExporter.Create(vm.ActiveNote!, "note");
        Assert.False(export.HasMissingOrUnreadableImages);
        using var archive = new ZipArchive(new MemoryStream(export.Content));
        using var reader = new StreamReader(archive.GetEntry("note.md")!.Open(), Encoding.UTF8);
        var markdown = reader.ReadToEnd();
        Assert.Contains("![Screenshot](", markdown);
        Assert.Contains("![Screenshot 2](", markdown);
    }

    private async Task<(NotesToolViewModel Vm, CountingNotesStore Store, FakeImageCapture Capture)> CreateAsync(
        params NoteBlock[] blocks) => await CreateAsync(blocks, null);

    private async Task<(NotesToolViewModel Vm, CountingNotesStore Store, FakeImageCapture Capture)> CreateAsync(
        TextNoteBlock text, INotesImageStore imageStore) => await CreateAsync([text], imageStore);

    private async Task<(NotesToolViewModel Vm, CountingNotesStore Store, FakeImageCapture Capture)> CreateAsync(
        NoteBlock[] blocks, INotesImageStore? imageStore)
    {
        var note = new NoteDocument
        {
            Title = "Note",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            Blocks = new ObservableCollection<NoteBlock>(blocks)
        };
        var store = new CountingNotesStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });
        var capture = new FakeImageCapture();
        var vm = new NotesToolViewModel(store, TimeSpan.FromHours(1),
            imageStore: imageStore ?? new LocalNotesImageStore(_assets),
            screenImageCaptureService: capture);
        await vm.InitializeAsync();
        return (vm, store, capture);
    }

    private static IEnumerable<string> Shape(IEnumerable<NoteBlock> blocks) => blocks.Select(block => block switch
    {
        TextNoteBlock text => $"text:{text.Text}:{text.PreserveBoundaryBefore}",
        ImageNoteBlock => "image",
        _ => block.GetType().Name
    });

    internal static byte[] Bmp(int width, int height, int seed = 1) =>
        Encode(new BmpBitmapEncoder(), width, height, seed);

    private static byte[] Png(int width, int height) => Encode(new PngBitmapEncoder(), width, height, 1);

    private static byte[] Encode(BitmapEncoder encoder, int width, int height, int seed)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)((i * seed + i / 7) % 251);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Pixels(byte[] encoded)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(encoded), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 0;
        return pixels;
    }

    private sealed class FakeImageCapture : IScreenImageCaptureService
    {
        private ScreenImageCaptureResult? _last;

        public Func<ScreenImageCaptureResult> Next { get; set; } =
            () => ScreenImageCaptureResult.Captured(new CapturedScreenImage(Bmp(12, 8)));
        public Action? During { get; set; }
        public Task? Gate { get; set; }
        public int Calls { get; private set; }
        public bool LastResultDisposed => _last?.Image is { } image && IsDisposed(image);

        public async Task<ScreenImageCaptureResult> CaptureImageAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Gate is not null) await Gate;
            During?.Invoke();
            return _last = Next();
        }

        private static bool IsDisposed(CapturedScreenImage image)
        {
            try { _ = image.Data; return false; }
            catch (ObjectDisposedException) { return true; }
        }
    }

    private sealed class FailingImageStore : INotesImageStore
    {
        public Task<ManagedNoteImage> ImportPngAsync(byte[] pngBytes, CancellationToken cancellationToken = default) =>
            throw new IOException("disk full");
        public Task<ManagedNoteImage> ImportFileAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new IOException("disk full");
        public string GetAbsolutePath(string assetFileName) => assetFileName;
        public Task DeleteAsync(string assetFileName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CountingNotesStore(NotesStorageState state) : INotesStore
    {
        public int SaveCount { get; private set; }
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState snapshot, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.CompletedTask;
        }
    }
}
