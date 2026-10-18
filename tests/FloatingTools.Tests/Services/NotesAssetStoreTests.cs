using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

/// <summary>
/// N9: the one Notes asset store — exact copies, collision-free names, atomic writes, and
/// names from notes.json treated as untrusted (only plain names inside the store resolve).
/// </summary>
public sealed class NotesAssetStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"notes-n9-assets-{Guid.NewGuid():N}");
    private readonly string _sources = Path.Combine(Path.GetTempPath(), $"notes-n9-sources-{Guid.NewGuid():N}");

    public NotesAssetStoreTests() => Directory.CreateDirectory(_sources);

    public void Dispose()
    {
        foreach (var directory in new[] { _root, _sources })
        {
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(directory, recursive: true);
        }
    }

    private NotesAssetStore Store => new(_root);

    private LocalNotesDocumentStore Documents => new(Store);

    /// <summary>A small but valid-looking PDF (the store only checks the "%PDF-" signature).</summary>
    internal static byte[] PdfBytes(int extraBytes = 0, string marker = "synthetic")
    {
        var head = Encoding.ASCII.GetBytes($"%PDF-1.4\n% {marker}\n1 0 obj << /Type /Catalog >> endobj\n");
        var tail = Encoding.ASCII.GetBytes("\ntrailer << /Root 1 0 R >>\n%%EOF\n");
        var bytes = new byte[head.Length + extraBytes + tail.Length];
        head.CopyTo(bytes, 0);
        for (var index = 0; index < extraBytes; index++) bytes[head.Length + index] = (byte)('a' + index % 26);
        tail.CopyTo(bytes, head.Length + extraBytes);
        return bytes;
    }

    private string Source(string name, byte[] bytes)
    {
        var path = Path.Combine(_sources, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string[] StoredFiles() => Directory.Exists(_root) ? Directory.GetFiles(_root).Select(path => Path.GetFileName(path)).ToArray() : [];

    // ------------------------------------------------------------------ copying (1–6)

    [Fact]
    public async Task APdf_IsCopiedExactly_TheSourceStaysAsItWas()
    {
        var bytes = PdfBytes(5000);
        var source = Source("Lecture.pdf", bytes);
        var written = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, written);
        File.SetAttributes(source, FileAttributes.ReadOnly); // only ever read

        var managed = await Documents.ImportPdfAsync(source);

        Assert.Equal("Lecture.pdf", managed.FileName);
        Assert.Equal(bytes.LongLength, managed.Size);
        Assert.Matches("^[0-9a-f]{32}\\.pdf$", managed.AssetFileName);
        Assert.Equal(Path.Combine(_root, managed.AssetFileName), managed.AbsolutePath);
        Assert.Equal(bytes, File.ReadAllBytes(managed.AbsolutePath));
        Assert.True(File.Exists(source));
        Assert.Equal(bytes, File.ReadAllBytes(source));
        Assert.Equal(written, File.GetLastWriteTimeUtc(source));
        Assert.Equal([managed.AssetFileName], StoredFiles()); // no temporary file left
    }

    [Fact]
    public async Task TheSameFileNameTwice_GivesTwoSeparateCopies()
    {
        var first = await Documents.ImportPdfAsync(Source("lecture.pdf", PdfBytes(10, "first")));
        var second = await Documents.ImportPdfAsync(Source("lecture.pdf", PdfBytes(20, "second")));

        Assert.NotEqual(first.AssetFileName, second.AssetFileName);
        Assert.Equal("lecture.pdf", first.FileName);
        Assert.Equal("lecture.pdf", second.FileName);
        Assert.Contains("first", Encoding.ASCII.GetString(File.ReadAllBytes(first.AbsolutePath)));
        Assert.Contains("second", Encoding.ASCII.GetString(File.ReadAllBytes(second.AbsolutePath)));
    }

    [Fact]
    public async Task UppercaseExtensions_AreAccepted_AndStoredLowercase()
    {
        var managed = await Documents.ImportPdfAsync(Source("Scan.PDF", PdfBytes()));

        Assert.EndsWith(".pdf", managed.AssetFileName, StringComparison.Ordinal);
        Assert.Equal("Scan.PDF", managed.FileName);
    }

    [Fact]
    public async Task AMissingSource_AddsNothing()
    {
        var exception = await Assert.ThrowsAsync<NoteDocumentException>(() => Documents.ImportPdfAsync(Path.Combine(_sources, "gone.pdf")));

        Assert.Contains("could not be found", exception.Message);
        Assert.Empty(StoredFiles());
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("tool.exe")]
    [InlineData("archive.pdf.zip")]
    [InlineData("noextension")]
    public async Task OtherFileTypes_AreRefused(string name)
    {
        var exception = await Assert.ThrowsAsync<NoteDocumentException>(() => Documents.ImportPdfAsync(Source(name, PdfBytes())));

        Assert.Contains("Only PDF", exception.Message);
        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task AFileNamedPdfThatIsNotAPdf_IsRefused()
    {
        var exception = await Assert.ThrowsAsync<NoteDocumentException>(() =>
            Documents.ImportPdfAsync(Source("fake.pdf", Encoding.ASCII.GetBytes("MZ this is not a PDF at all"))));

        Assert.Contains("not a PDF", exception.Message);
        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task ASignatureAfterLeadingBytes_IsStillAPdf()
    {
        var bytes = Encoding.ASCII.GetBytes(new string(' ', 300)).Concat(PdfBytes()).ToArray();

        var managed = await Documents.ImportPdfAsync(Source("leading.pdf", bytes));

        Assert.Equal(bytes, File.ReadAllBytes(managed.AbsolutePath));
    }

    [Fact]
    public async Task AFailedCopy_LeavesNothingBehind()
    {
        await using var failing = new FailingStream(PdfBytes(200_000), failAfter: 100_000);

        await Assert.ThrowsAsync<IOException>(() => Store.WriteNewAsync(failing, ".pdf"));

        Assert.Empty(StoredFiles()); // neither a partial nor a final file
    }

    [Fact]
    public async Task ACancelledCopy_LeavesNothingBehind()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store.WriteNewAsync(new MemoryStream(PdfBytes(1000)), ".pdf", cancel.Token));

        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task ASourceLockedByAnotherApp_IsReportedAsUnreadable()
    {
        var source = Source("locked.pdf", PdfBytes());
        await using var holder = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var exception = await Assert.ThrowsAsync<NoteDocumentException>(() => Documents.ImportPdfAsync(source));

        Assert.Contains("could not be read", exception.Message);
        Assert.Empty(StoredFiles());
    }

    [Fact]
    public async Task AnOldInterruptedWrite_IsCleanedUp_ARecentOneIsNot()
    {
        Directory.CreateDirectory(_root);
        var stale = Path.Combine(_root, $"{Guid.NewGuid():N}.pdf.partial");
        var recent = Path.Combine(_root, $"{Guid.NewGuid():N}.pdf.partial");
        File.WriteAllText(stale, "x");
        File.WriteAllText(recent, "y");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-3));

        await Store.WriteNewAsync(new MemoryStream(PdfBytes()), ".pdf");

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public async Task ALargeDocument_IsStreamedInSmallChunks_NeverReadWhole()
    {
        const long length = 48L * 1024 * 1024;
        await using var source = new GeneratedStream(length);

        var stored = await Store.WriteNewAsync(source, ".pdf");

        Assert.Equal(length, stored.Length);
        Assert.Equal(length, new FileInfo(stored.AbsolutePath).Length);
        Assert.InRange(source.LargestRead, 1, 128 * 1024); // the copy buffer, not the file
    }

    [Fact]
    public async Task ALargePdfFile_IsCopiedWhole()
    {
        var source = Path.Combine(_sources, "large.pdf");
        await using (var file = new FileStream(source, FileMode.CreateNew))
        {
            await file.WriteAsync(PdfBytes());
            var chunk = new byte[1024 * 1024];
            for (var index = 0; index < 24; index++) await file.WriteAsync(chunk);
        }

        var managed = await Documents.ImportPdfAsync(source);

        Assert.Equal(new FileInfo(source).Length, managed.Size);
        Assert.Equal(new FileInfo(source).Length, new FileInfo(managed.AbsolutePath).Length);
    }

    // ------------------------------------------------------------------ resolving (7–10)

    [Fact]
    public void AnAssetName_ResolvesInsideTheStore()
    {
        var name = $"{Guid.NewGuid():N}.pdf";

        Assert.Equal(Path.Combine(Path.GetFullPath(_root), name), Store.Resolve(name));
        Assert.True(NotesAssetStore.IsValidAssetFileName(name));
    }

    [Theory]
    [InlineData(@"..\secret.pdf")]
    [InlineData("../secret.pdf")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData(@"sub\a.pdf")]
    [InlineData("sub/a.pdf")]
    [InlineData(@"C:\Windows\notepad.exe")]
    [InlineData(@"C:secret.pdf")]
    [InlineData(@"\\server\share\a.pdf")]
    [InlineData(@"\secret.pdf")]
    [InlineData("a.pdf:stream")]
    [InlineData("a.pdf.partial")]
    [InlineData(" a.pdf")]
    [InlineData("a.pdf.")]
    [InlineData("a<b.pdf")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void TraversalsRootedPathsAndMalformedNames_DoNotResolve(string? name)
    {
        Assert.False(NotesAssetStore.IsValidAssetFileName(name));
        Assert.Null(Store.Resolve(name));
        Assert.False(Store.Exists(name));
        Assert.Null(Documents.Resolve(name!));
    }

    [Fact]
    public async Task DeletingByAnUnsafeName_NeverTouchesAFileOutsideTheStore()
    {
        var outside = Source("outside.pdf", PdfBytes());
        Directory.CreateDirectory(_root);

        await Store.DeleteAsync(Path.Combine("..", Path.GetFileName(_sources), "outside.pdf"));
        await Store.DeleteAsync(outside);

        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task AMissingAsset_DoesNotExist_AndDeletingItIsHarmless()
    {
        var name = $"{Guid.NewGuid():N}.pdf";

        Assert.False(Store.Exists(name));
        await Store.DeleteAsync(name);
        Assert.NotNull(Store.Resolve(name)); // a valid name, just not there
    }

    // ------------------------------------------------------------------ images on the same store (15)

    [Fact]
    public async Task Images_AreStoredAsBefore_InTheSameStore()
    {
        var images = new LocalNotesImageStore(Store);

        var image = await images.ImportPngAsync(Png(3, 2));

        Assert.Matches("^[0-9a-f]{32}\\.png$", image.AssetFileName);
        Assert.Equal(Path.Combine(_root, image.AssetFileName), image.AbsolutePath);
        Assert.Equal(image.AbsolutePath, images.GetAbsolutePath(image.AssetFileName));
        Assert.Equal((3d, 2d), (image.NaturalWidth, image.NaturalHeight));
        Assert.Equal(string.Empty, images.GetAbsolutePath(@"..\outside.png")); // never outside the store
        await images.DeleteAsync(image.AssetFileName);
        Assert.False(File.Exists(image.AbsolutePath));
    }

    [Fact]
    public async Task AnExistingImageAsset_FromBefore_StillResolves()
    {
        Directory.CreateDirectory(_root);
        var legacy = $"{Guid.NewGuid():N}.jpg";
        await File.WriteAllBytesAsync(Path.Combine(_root, legacy), [1, 2, 3]);

        Assert.Equal(Path.Combine(_root, legacy), new LocalNotesImageStore(_root).GetAbsolutePath(legacy));
    }

    internal static byte[] Png(int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, new byte[width * height * 4], width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A long stream made up as it is read (no memory for its length), recording the largest read.</summary>
    internal sealed class GeneratedStream(long length) : Stream
    {
        private long _position;

        public int LargestRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            LargestRead = Math.Max(LargestRead, buffer.Length);
            var count = (int)Math.Min(buffer.Length, length - _position);
            buffer[..count].Fill((byte)'x');
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));
    }

    /// <summary>A stream that breaks partway through, like a disk or network failure mid-copy.</summary>
    private sealed class FailingStream(byte[] bytes, int failAfter) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => Fail() ?? base.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => Fail() ?? base.Read(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Fail() is { } failed ? ValueTask.FromResult(failed) : base.ReadAsync(buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Fail() is { } failed ? Task.FromResult(failed) : base.ReadAsync(buffer, offset, count, cancellationToken);

        private int? Fail() => Position >= failAfter ? throw new IOException("The device is not ready.") : null;
    }
}
