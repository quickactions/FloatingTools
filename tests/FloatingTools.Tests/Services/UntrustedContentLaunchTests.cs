using System.IO;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Services;

/// <summary>
/// What untrusted content (notes.json, imported files, AI answers) can make Windows open: only a
/// canonical http(s) link, and for "Open externally" only a real PDF in the Notes asset store.
/// Synthetic files in a temporary folder; nothing is launched.
/// </summary>
public sealed class UntrustedContentLaunchTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ft-launch-" + Guid.NewGuid().ToString("N")[..10]);

    public UntrustedContentLaunchTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string File(string name, byte[] bytes)
    {
        var path = Path.Combine(_folder, name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void ARealPdf_IsAPdf()
    {
        Assert.True(WindowsNoteDocumentService.IsPdf(File("a.pdf", "%PDF-1.7\n%synthetic\n"u8.ToArray())));
        Assert.True(WindowsNoteDocumentService.IsPdf(File("b.PDF", "%PDF-2.0"u8.ToArray())));
    }

    [Theory]
    [InlineData("tool.exe", "MZ\u0090\u0000synthetic")]
    [InlineData("tool.pdf.exe", "%PDF-1.7")]
    [InlineData("shortcut.lnk", "%PDF-1.7")]
    [InlineData("script.bat", "%PDF-1.7")]
    [InlineData("disguised.pdf", "MZ\u0090\u0000synthetic")]
    [InlineData("short.pdf", "%PD")]
    [InlineData("empty.pdf", "")]
    public void AnythingElse_IsNotHandedToTheShell(string name, string content)
    {
        Assert.False(WindowsNoteDocumentService.IsPdf(File(name, System.Text.Encoding.Latin1.GetBytes(content))));
    }

    [Fact]
    public async Task OpenExternally_RefusesANonPdf_BeforeTheShell()
    {
        var program = File("planted.exe", "MZ"u8.ToArray());

        Assert.Equal(NoteDocumentLaunchResult.Failed, await new WindowsNoteDocumentService().OpenAsync(program));
    }

    [Theory]
    [InlineData(@"http:\example.com\a", "http://example.com/a")]
    [InlineData("https://EXAMPLE.com", "https://example.com/")]
    public void ALink_ReachesTheShellInCanonicalForm(string url, string expected) => WpfTestApplication.Run(() =>
    {
        TestLinkLauncher.Instance.Clear();
        var opened = NoteLinks.TryOpen(url);

        if (opened) Assert.Equal([expected], TestLinkLauncher.Instance.Opened);
        else Assert.Empty(TestLinkLauncher.Instance.Opened);
    });
}
