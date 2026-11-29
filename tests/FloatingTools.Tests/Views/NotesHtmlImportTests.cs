using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using static FloatingTools.Tests.Views.NotesMarkdownImportTests;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N14 in the product Notes view: the overview's import takes an HTML file too and makes one
/// new, ordinary note of it — saved in a real notes.json, its embedded picture stored in the
/// Notes assets, its &lt;title&gt; the note's title — and a file that cannot be imported changes
/// nothing. (The picker is a test double; the files are synthetic, in a temp folder.)
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesHtmlImportTests : IDisposable
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"notes-n14-{Guid.NewGuid():N}");

    public NotesHtmlImportTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "files"));
        Directory.CreateDirectory(Path.Combine(_root, "notes-assets"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string NotesPath => Path.Combine(_root, "notes.json");
    private string Assets => Path.Combine(_root, "notes-assets");

    private string File(string name, string html, Encoding? encoding = null)
    {
        var path = Path.Combine(_root, "files", name);
        System.IO.File.WriteAllBytes(path, (encoding ?? new UTF8Encoding(false)).GetBytes(html));
        return path;
    }

    private (NotesToolViewModel Vm, FakeImport Import, Window Window) Open()
    {
        var import = new FakeImport();
        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1), importService: import,
            imageStore: new LocalNotesImageStore(Assets));
        Wait(vm.InitializeAsync());
        var window = new Window { Content = new NotesToolView { DataContext = vm }, Width = 420, Height = 520, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        return (vm, import, window);
    }

    private static void Import(NotesToolViewModel vm, FakeImport import, string path)
    {
        import.Picks.Enqueue(path);
        Wait(vm.ImportMarkdownCommand.ExecuteAsync(null));
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
    }

    [Fact]
    public void AnHtmlFile_BecomesOneNewNote_WithItsTitleTextAndEmbeddedPicture_SavedAndReopened() => WpfTestApplication.Run(() =>
    {
        var path = File("lecture.html", $"""
            <!doctype html><html><head><title>Probability lecture</title><script>alert('never')</script></head>
            <body><h1>Week 3</h1><p>The <b>expected value</b> and <a href="https://example.com/ev">a link</a>.</p>
            <p><img src="data:image/png;base64,{Png}" alt="diagram"></p><ul><li>one</li><li>two</li></ul></body></html>
            """);
        var (vm, import, window) = Open();
        try
        {
            var previous = vm.ActiveNote;
            Import(vm, import, path);
            Assert.Empty(import.Failures);
            var note = vm.ActiveNote!;
            Assert.NotSame(previous, note); // a new note (the empty starting note is not kept)
            Assert.Contains(note, vm.Notes);
            Assert.Equal("Probability lecture", note.Title);
            Assert.True(note.HasManualTitle);
            var image = Assert.Single(note.Blocks.OfType<ImageNoteBlock>());
            Assert.Equal("diagram", image.Title);
            Assert.True(System.IO.File.Exists(Path.Combine(Assets, image.AssetFileName)), "the picture is in the Notes assets");
            Assert.Equal((1d, 1d), (image.NaturalWidth, image.NaturalHeight));
            var text = string.Join("\n", note.Blocks.OfType<TextNoteBlock>().Select(block => block.Text));
            Assert.Contains("Week 3", text);
            Assert.Contains("• one", text);
            Assert.DoesNotContain("alert", text);
            Assert.True(window.Content is NotesToolView view
                && NotesOverviewTests.Descendants(view).OfType<NoteRichTextEditor>().Any(editor => editor.Text.Contains("expected value", StringComparison.Ordinal)));
        }
        finally
        {
            window.Close();
        }

        // Reopened from the saved file: the same note, the same picture.
        var (again, _, second) = Open();
        try
        {
            var note = again.Notes.Single(candidate => candidate.Title == "Probability lecture");
            var image = Assert.Single(note.Blocks.OfType<ImageNoteBlock>());
            Assert.True(System.IO.File.Exists(Path.Combine(Assets, image.AssetFileName)));
            Assert.Contains(note.Blocks.OfType<TextNoteBlock>(), block => block.Text.Contains("expected value", StringComparison.Ordinal));
        }
        finally
        {
            second.Close();
        }
    });

    [Fact]
    public void AHebrewPageInWindows1255_IsReadAsHebrew() => WpfTestApplication.Run(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var path = File("hebrew.htm", "<html><head><meta charset=\"windows-1255\"></head><body><p>סיכום הרצאה</p><p>שלום עולם</p></body></html>", Encoding.GetEncoding(1255));
        var (vm, import, window) = Open();
        try
        {
            Import(vm, import, path);
            var block = Assert.Single(vm.ActiveNote!.Blocks.OfType<TextNoteBlock>());
            Assert.Equal("סיכום הרצאה\n\nשלום עולם", block.Text);
            Assert.Equal("סיכום הרצאה", vm.ActiveTitle); // no <title>: the automatic title, from the first line
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void AFileThatCannotBeImported_ChangesNothing_AndSaysWhy() => WpfTestApplication.Run(() =>
    {
        var path = Path.Combine(_root, "files", "huge.html");
        using (var stream = System.IO.File.Create(path)) stream.SetLength(FloatingTools.App.Notes.Import.HtmlImport.MaximumBytes + 1);
        var (vm, import, window) = Open();
        try
        {
            var before = vm.Notes.Count;
            var active = vm.ActiveNote;
            Import(vm, import, path);
            Assert.Equal(before, vm.Notes.Count);
            Assert.Same(active, vm.ActiveNote);
            var (file, reason) = Assert.Single(import.Failures);
            Assert.Equal("huge.html", file);
            Assert.Contains("too large", reason, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void ADamagedEmbeddedPicture_IsLeftOut_TheRestIsImported() => WpfTestApplication.Run(() =>
    {
        var damaged = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5]); // a PNG signature, then nothing
        var path = File("damaged.html", $"<p>Before</p><p><img src=\"data:image/png;base64,{damaged}\" alt=\"broken\"></p><p>After</p>");
        var (vm, import, window) = Open();
        try
        {
            Import(vm, import, path);
            Assert.Empty(import.Failures);
            Assert.Empty(vm.ActiveNote!.Blocks.OfType<ImageNoteBlock>());
            Assert.Contains(vm.ActiveNote!.Blocks.OfType<TextNoteBlock>(), block => block.Text.Contains("After", StringComparison.Ordinal));
            Assert.Empty(Directory.GetFiles(Assets));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void AMarkdownFile_StillGoesToTheMarkdownImport() => WpfTestApplication.Run(() =>
    {
        var path = File("notes.md", "# Heading\n\n**bold** <b>not html here</b>");
        var (vm, import, window) = Open();
        try
        {
            Import(vm, import, path);
            var block = Assert.Single(vm.ActiveNote!.Blocks.OfType<TextNoteBlock>());
            Assert.Equal("Heading\n\nbold not html here", block.Text);
        }
        finally
        {
            window.Close();
        }
    });
}
