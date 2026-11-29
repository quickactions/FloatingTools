using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FloatingTools.App.Notes.Import;

/// <summary>
/// N14: an HTML file → the content of a new note, read and converted off the UI thread (the
/// file is read once, never written, kept or watched; nothing it references is fetched). Like
/// Markdown import, the caller adds the result as one new note, or nothing.
/// </summary>
public static partial class HtmlImport
{
    /// <summary>
    /// The largest file read: 4 MB. HTML is mostly markup (and may embed pictures), so the
    /// file may be larger than a Markdown file of the same text; the text it gives is held to
    /// <see cref="MaximumTextCharacters"/>, which is what the Notes page must lay out.
    /// </summary>
    public const long MaximumBytes = 4L * 1024 * 1024;

    /// <summary>About the text of a 600 KB Markdown file: a few seconds to show at most (see <see cref="MarkdownImport.MaximumBytes"/>).</summary>
    public const int MaximumTextCharacters = 600_000;

    public static readonly string[] Extensions = [".html", ".htm", ".xhtml"];

    public static bool IsHtmlFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static async Task<HtmlImportResult> ReadAsync(string path, MarkdownImportOptions options, CancellationToken cancellationToken = default)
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

    public static Task<HtmlImportResult> ConvertAsync(byte[] bytes, MarkdownImportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaximumBytes) throw TooLarge();
        var completion = new TaskCompletionSource<HtmlImportResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = HtmlNoteConverter.Convert(Decode(bytes), options);
                var characters = result.Blocks.OfType<Models.TextNoteBlock>().Sum(block => block.Text.Length);
                if (characters > MaximumTextCharacters) throw new NoteImportException($"The page has too much text to import (more than {MaximumTextCharacters / 1000:N0} thousand characters).");
                completion.SetResult(result);
            }
            catch (NoteImportException exception)
            {
                completion.SetException(exception);
            }
            catch (OperationCanceledException exception)
            {
                completion.SetCanceled(exception.CancellationToken);
            }
            catch (OutOfMemoryException exception)
            {
                completion.SetException(TooLarge(exception));
            }
            catch (Exception exception)
            {
                completion.SetException(new NoteImportException("The HTML could not be read.", exception));
            }
        }, maxStackSize: 16 * 1024 * 1024)
        {
            IsBackground = true,
            Name = "FloatingTools HTML import"
        };
        worker.Start();
        return completion.Task;
    }

    /// <summary>
    /// The page's text: the encoding its byte order mark says; else the charset its &lt;meta&gt;
    /// declares (UTF-8, Windows-1255 and ISO-8859-8 Hebrew, Windows-1252 …); else UTF-8, or
    /// Windows-1252 when the bytes are not UTF-8 (what browsers assume for such pages).
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (HasBom(bytes)) return MarkdownImport.Decode(bytes);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        var declared = Charset().Match(head) is { Success: true } match ? match.Groups["name"].Value.Trim() : null;
        Encoding? encoding = null;
        if (declared is not null && !declared.Equals("utf-8", StringComparison.OrdinalIgnoreCase) && !declared.Equals("utf8", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                encoding = Encoding.GetEncoding(declared, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
            }
            catch (ArgumentException)
            {
                encoding = null; // an unknown name: read as UTF-8
            }
        }

        string text;
        if (encoding is not null)
        {
            text = encoding.GetString(bytes);
        }
        else
        {
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                text = Encoding.GetEncoding(1252).GetString(bytes);
            }
        }

        if (text.Contains('\0')) throw new NoteImportException("The file does not look like an HTML text file.");
        return text;
    }

    private static bool HasBom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
        || bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF);

    [GeneratedRegex("""<meta[^>]+charset\s*=\s*["']?(?<name>[A-Za-z0-9_\-:]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Charset();

    private static NoteImportException TooLarge(Exception? inner = null) =>
        new($"The file is too large to import (the limit is {MaximumBytes / (1024 * 1024)} MB).", inner);

    /// <summary>The note's title: the page's &lt;title&gt;, else its file name without the extension.</summary>
    public static string TitleFor(HtmlImportResult result, string path) =>
        string.IsNullOrWhiteSpace(result.Title) ? MarkdownImport.FallbackTitle(path) : result.Title;
}
