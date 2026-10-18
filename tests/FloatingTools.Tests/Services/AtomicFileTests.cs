using System.IO;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

/// <summary>N8B: an export either replaces the file completely or leaves it as it was.</summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"FloatingTools-atomic-{Guid.NewGuid():N}");

    public AtomicFileTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task WritesTheCompleteContent_AndLeavesNoTemporaryFile()
    {
        var path = Path.Combine(_directory, "note.pdf");

        await AtomicFile.WriteAllBytesAsync(path, [1, 2, 3, 4]);

        Assert.Equal([1, 2, 3, 4], await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task ReplacesAnExistingFileWholly()
    {
        var path = Path.Combine(_directory, "note.pdf");
        await File.WriteAllBytesAsync(path, new byte[1000]);

        await AtomicFile.WriteAllBytesAsync(path, [9, 8, 7]);

        Assert.Equal([9, 8, 7], await File.ReadAllBytesAsync(path));
        Assert.Single(Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task AFailedWriteLeavesTheExistingFileUntouched()
    {
        var path = Path.Combine(_directory, "note.pdf");
        await File.WriteAllBytesAsync(path, [5, 5, 5]);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AtomicFile.WriteAllBytesAsync(path, [1, 2, 3], cancellation.Token));

        Assert.Equal([5, 5, 5], await File.ReadAllBytesAsync(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task AMissingFolderIsAnErrorAndCreatesNothing()
    {
        var path = Path.Combine(_directory, "missing", "note.pdf");

        await Assert.ThrowsAnyAsync<IOException>(() => AtomicFile.WriteAllBytesAsync(path, [1]));

        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task AFileOpenElsewhereIsNotOverwrittenPartially()
    {
        var path = Path.Combine(_directory, "note.pdf");
        await File.WriteAllBytesAsync(path, [5, 5, 5]);
        await using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        // Windows refuses to replace a file that is open elsewhere (access denied, or a sharing violation).
        var failure = await Record.ExceptionAsync(() => AtomicFile.WriteAllBytesAsync(path, [1, 2, 3]));
        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());

        held.Position = 0;
        var content = new byte[3];
        await held.ReadExactlyAsync(content);
        Assert.Equal([5, 5, 5], content);
        Assert.Equal([path], Directory.GetFileSystemEntries(_directory));
    }
}
