using System.IO;
using Microsoft.Win32.SafeHandles;

namespace FloatingTools.App.Services.Pdf.Pdfium;

/// <summary>
/// The bytes PDFium reads, on demand, from the Notes-owned copy. The handle is read-only and
/// shares read, write and delete, so another app (the default PDF viewer via Open externally,
/// an editor saving annotations, a later cleanup) is never blocked by an open reader. The file
/// is not loaded into memory.
/// </summary>
internal sealed class PdfiumFileSource : IDisposable
{
    private readonly SafeFileHandle _handle;

    private PdfiumFileSource(SafeFileHandle handle, long length)
    {
        _handle = handle;
        Length = length;
    }

    public long Length { get; }

    public static PdfiumFileSource Open(string path)
    {
        var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        try
        {
            return new PdfiumFileSource(handle, RandomAccess.GetLength(handle));
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Fills <paramref name="buffer"/> from <paramref name="position"/>; false at a short read or error.</summary>
    public bool Read(long position, Span<byte> buffer)
    {
        if (_handle.IsClosed || position < 0 || position + buffer.Length > Length) return false;
        while (!buffer.IsEmpty)
        {
            var read = RandomAccess.Read(_handle, buffer, position);
            if (read <= 0) return false;
            buffer = buffer[read..];
            position += read;
        }

        return true;
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>What the progressive renderer's pause callback checks (see <see cref="PdfiumNative.NeedToPauseNow"/>).</summary>
internal sealed class PdfiumPauseState(CancellationToken token)
{
    public bool IsCancellationRequested => token.IsCancellationRequested;
}
