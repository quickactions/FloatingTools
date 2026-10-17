using System.IO;
using System.Text;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.Import;

/// <summary>N8: reading a Markdown file — strict decoding, bounded size, off the calling thread, never written.</summary>
public sealed class MarkdownImportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"notes-n8-import-{Guid.NewGuid():N}");

    public MarkdownImportTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static MarkdownImportOptions Options => MarkdownNoteConverterTests.Options;

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static async Task<string> FailureOf(Func<Task> import) =>
        (await Assert.ThrowsAsync<NoteImportException>(import)).Message;

    // ------------------------------------------------------------------ decoding

    [Fact]
    public void Utf8_WithAndWithoutItsByteOrderMark_DecodesExactly()
    {
        const string text = "# שלום Título 🎉\r\nline";
        var plain = Encoding.UTF8.GetBytes(text);

        Assert.Equal(text, MarkdownImport.Decode(plain));
        Assert.Equal(text, MarkdownImport.Decode([.. Encoding.UTF8.GetPreamble(), .. plain]));
    }

    [Fact]
    public void Utf16_WithItsByteOrderMark_Decodes()
    {
        const string text = "# Heading שלום";

        Assert.Equal(text, MarkdownImport.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]));
        Assert.Equal(text, MarkdownImport.Decode([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(text)]));
    }

    [Theory]
    [InlineData(new byte[] { 0x48, 0x69, 0xC3, 0x28 })]                 // a broken UTF-8 sequence
    [InlineData(new byte[] { 0xF9, 0xEC, 0xE5, 0xED, 0x20, 0x41 })]     // "שלום" in Windows-1255: not UTF-8
    [InlineData(new byte[] { 0x63, 0x61, 0x66, 0xE9 })]                 // "café" in Windows-1252
    public void TextThatIsNotUtf8_IsRefused_NeverReplacedWithJunk(byte[] bytes)
    {
        var exception = Assert.Throws<NoteImportException>(() => MarkdownImport.Decode(bytes));

        Assert.Contains("UTF-8", exception.Message);
    }

    [Fact]
    public void BinaryContent_IsRefused()
    {
        var exception = Assert.Throws<NoteImportException>(() => MarkdownImport.Decode([0x89, 0x50, 0x4E, 0x47, 0x00, 0x00]));
        Assert.NotNull(exception.Message);
        Assert.Throws<NoteImportException>(() => MarkdownImport.Decode(Encoding.UTF8.GetBytes("text\0more")));
    }

    // ------------------------------------------------------------------ reading

    [Fact]
    public async Task ReadingAFile_LeavesItExactlyAsItWas()
    {
        var bytes = Encoding.UTF8.GetBytes("# Kept\n\n**as** it was");
        var path = Write("kept.md", bytes);
        var written = File.GetLastWriteTimeUtc(path);
        File.SetAttributes(path, FileAttributes.ReadOnly); // read-only files import too: nothing is written

        try
        {
            var result = await MarkdownImport.ReadAsync(path, Options);

            Assert.Single(result.Blocks);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(written, File.GetLastWriteTimeUtc(path));
            Assert.Equal([path], Directory.GetFiles(_directory)); // no copy, no side file
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task AMissingFile_SaysSo() =>
        Assert.Contains("could not be found", await FailureOf(() => MarkdownImport.ReadAsync(Path.Combine(_directory, "gone.md"), Options)));

    [Fact]
    public async Task AFileOpenedExclusivelyElsewhere_SaysItCouldNotBeRead()
    {
        var path = Write("locked.md", Encoding.UTF8.GetBytes("locked"));
        using var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Contains("could not be read", await FailureOf(() => MarkdownImport.ReadAsync(path, Options)));
    }

    [Fact]
    public async Task AFileOverTheLimit_IsRefusedBeforeItIsRead()
    {
        var path = Path.Combine(_directory, "huge.md");
        using (var stream = new FileStream(path, FileMode.CreateNew))
            stream.SetLength(MarkdownImport.MaximumBytes + 1);

        var message = await FailureOf(() => MarkdownImport.ReadAsync(path, Options));

        Assert.Contains("too large", message);
        Assert.Contains("the limit is 512 KB", message);
    }

    [Fact]
    public async Task AFileAtTheLimit_IsImported()
    {
        var line = "Plain words of a long but reasonable document, nothing special here.\n\n";
        var builder = new StringBuilder();
        while (builder.Length + line.Length <= MarkdownImport.MaximumBytes) builder.Append(line);
        var path = Write("limit.md", Encoding.UTF8.GetBytes(builder.ToString()));

        var result = await MarkdownImport.ReadAsync(path, Options);

        var blocks = result.Blocks.Cast<TextNoteBlock>().ToList();
        Assert.StartsWith("Plain words", blocks[0].Text);
        Assert.Equal(builder.ToString().Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Length,
            blocks.Sum(block => block.Text.Split("\n\n").Length)); // every paragraph, across moderate blocks
    }

    [Fact]
    public async Task Conversion_RunsOffTheCallingThread()
    {
        var caller = Environment.CurrentManagedThreadId;
        var converter = -1;
        var options = new MarkdownImportOptions(12, latex =>
        {
            converter = Environment.CurrentManagedThreadId;
            return true;
        });

        await MarkdownImport.ConvertAsync(Encoding.UTF8.GetBytes("a $x$ b"), options);

        Assert.NotEqual(-1, converter);
        Assert.NotEqual(caller, converter);
    }

    [Fact]
    public async Task ACancelledImport_GivesNothing()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MarkdownImport.ConvertAsync(Encoding.UTF8.GetBytes("text"), Options, cancelled.Token));
    }

    [Fact]
    public async Task AnUnexpectedConverterFailure_BecomesAShortImportError()
    {
        var options = new MarkdownImportOptions(12, _ => throw new InvalidOperationException("renderer exploded"));

        var message = await FailureOf(() => MarkdownImport.ConvertAsync(Encoding.UTF8.GetBytes("a $x$ b"), options));

        Assert.Equal("The Markdown could not be read.", message);
    }

    // ------------------------------------------------------------------ titles

    [Theory]
    [InlineData(@"C:\notes\Meeting notes.md", "Meeting notes")]
    [InlineData(@"C:\notes\סיכום.markdown", "סיכום")]
    [InlineData(@"C:\notes\.md", "Imported note")]
    [InlineData(@"C:\notes\   .md", "Imported note")]
    public void FallbackTitle_IsTheFileNameWithoutItsExtension(string path, string expected) =>
        Assert.Equal(expected, MarkdownImport.FallbackTitle(path));

    [Fact]
    public void FallbackTitle_IsNoLongerThanAManualTitle()
    {
        var title = MarkdownImport.FallbackTitle(Path.Combine(_directory, new string('x', 200) + ".md"));

        Assert.Equal(NoteTitleGenerator.MaximumManualTitleLength, title.Length);
    }
}
