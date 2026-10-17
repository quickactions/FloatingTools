using System.IO;
using System.Text;
using FloatingTools.App.Models;

namespace FloatingTools.App.Notes.Import;

/// <summary>An import that did not happen, with what to tell the user.</summary>
public sealed class NoteImportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// N8: a Markdown file → the content of a new note, all off the UI thread: the file is read
/// once (never written, never kept, never watched), decoded strictly, parsed and converted.
/// Nothing here touches the notes; the caller adds the result as one new note, or nothing.
/// </summary>
public static class MarkdownImport
{
    /// <summary>
    /// The largest file imported: 512 KB, some 80,000 words — far beyond a typical Markdown
    /// file (a long README is tens of KB). Reading and converting run off the UI thread at any
    /// size, but showing the note does not: the Notes page lays out all of a note's text at
    /// once, about 7 ms per KB (measured, N8), so this keeps the longest wait after an import
    /// to a few seconds. A larger file is refused with a short message rather than freezing.
    /// </summary>
    public const long MaximumBytes = 512L * 1024;

    public static readonly string[] Extensions = [".md", ".markdown"];

    /// <summary>Reads, decodes and converts <paramref name="path"/>; throws <see cref="NoteImportException"/>.</summary>
    public static async Task<MarkdownImportResult> ReadAsync(string path, MarkdownImportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        byte[] bytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new NoteImportException("The file could not be found.");
            if (info.Length > MaximumBytes) throw TooLarge();
            bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new NoteImportException("The file could not be read.", exception);
        }

        return await ConvertAsync(bytes, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Decodes and converts on a worker thread with a deep stack (nested Markdown can be deep).</summary>
    public static Task<MarkdownImportResult> ConvertAsync(byte[] bytes, MarkdownImportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaximumBytes) throw TooLarge();
        var completion = new TaskCompletionSource<MarkdownImportResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = Decode(bytes);
                completion.SetResult(MarkdownNoteConverter.Convert(text, options));
            }
            catch (NoteImportException exception)
            {
                completion.SetException(exception);
            }
            catch (OperationCanceledException exception)
            {
                completion.SetCanceled(exception.CancellationToken);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                completion.SetException(new NoteImportException("The Markdown could not be read.", exception));
            }
            catch (OutOfMemoryException exception)
            {
                completion.SetException(TooLarge(exception));
            }
        }, maxStackSize: 16 * 1024 * 1024)
        {
            IsBackground = true,
            Name = "FloatingTools Markdown import"
        };
        worker.Start();
        return completion.Task;
    }

    /// <summary>
    /// The file's text: UTF-8 (with or without its byte order mark), or UTF-16/UTF-32 when a
    /// byte order mark says so. Decoding is strict — bytes that are not valid text in that
    /// encoding stop the import rather than turn into replacement characters.
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var (encoding, preamble) = Detect(bytes);
        string text;
        try
        {
            text = encoding.GetString(bytes, preamble, bytes.Length - preamble);
        }
        catch (DecoderFallbackException exception)
        {
            throw new NoteImportException("The file is not UTF-8 text. Save it as UTF-8 and import it again.", exception);
        }

        if (text.Contains('\0')) throw new NoteImportException("The file does not look like a Markdown text file.");
        return text;
    }

    private static (Encoding Encoding, int Preamble) Detect(byte[] bytes)
    {
        if (StartsWith(bytes, 0xEF, 0xBB, 0xBF)) return (new UTF8Encoding(false, true), 3);
        if (StartsWith(bytes, 0xFF, 0xFE, 0x00, 0x00)) return (new UTF32Encoding(false, false, true), 4);
        if (StartsWith(bytes, 0x00, 0x00, 0xFE, 0xFF)) return (new UTF32Encoding(true, false, true), 4);
        if (StartsWith(bytes, 0xFF, 0xFE)) return (new UnicodeEncoding(false, false, true), 2);
        if (StartsWith(bytes, 0xFE, 0xFF)) return (new UnicodeEncoding(true, false, true), 2);
        return (new UTF8Encoding(false, true), 0);
    }

    private static NoteImportException TooLarge(Exception? inner = null) =>
        new($"The file is too large to import (the limit is {MaximumBytes / 1024} KB).", inner);

    private static bool StartsWith(byte[] bytes, params byte[] prefix) =>
        bytes.Length >= prefix.Length && bytes.AsSpan(0, prefix.Length).SequenceEqual(prefix);

    /// <summary>The note's title when the file had nothing to show: its name without the extension.</summary>
    public static string FallbackTitle(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path)?.Trim();
        return string.IsNullOrEmpty(stem) ? "Imported note" : stem[..Math.Min(stem.Length, Services.NoteTitleGenerator.MaximumManualTitleLength)];
    }
}
