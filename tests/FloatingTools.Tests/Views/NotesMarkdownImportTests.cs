using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;
using FloatingTools.Tests.Notes.Formatting;
using FloatingTools.Tests.Notes.Import;
using Xunit.Abstractions;

namespace FloatingTools.Tests.Views;

/// <summary>
/// N8 in the product Notes view: Import Markdown… in the overview's actions → the picked file
/// becomes one new, ordinary, editable note, saved like any other (a real notes.json in a temp
/// folder; the picker is a test double — never the Windows dialog, never the user's files).
/// </summary>
[Collection(WpfResourceCollection.Name)]
public sealed class NotesMarkdownImportTests(ITestOutputHelper output) : IDisposable
{
    internal const string Sample = """
        # Imported heading

        Some **bold words** and *italic words* with a [link](https://example.com/n8).

        - first item
        - second item

        Energy $E=mc^2$ inline.
        """;

    private readonly string _root = CreateRoot();

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"notes-n8-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "store"));
        Directory.CreateDirectory(Path.Combine(root, "files"));
        return root;
    }

    private string StoreDirectory => Path.Combine(_root, "store");
    private string FilesDirectory => Path.Combine(_root, "files");
    private string NotesPath => Path.Combine(StoreDirectory, "notes.json");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    // ------------------------------------------------------------------ harness

    internal sealed class FakeImport : INoteImportService
    {
        public Queue<string?> Picks { get; } = new();
        public int PickCount { get; private set; }
        public List<(string File, string Reason)> Failures { get; } = [];

        public Task<string?> PickMarkdownFileAsync(CancellationToken cancellationToken = default)
        {
            PickCount++;
            return Task.FromResult(Picks.Count > 0 ? Picks.Dequeue() : null);
        }

        public void ShowImportFailed(string fileName, string reason) => Failures.Add((fileName, reason));
    }

    internal sealed class Harness : IDisposable
    {
        public Harness(INotesStore store, FakeImport import, double width = 380, double height = 480)
        {
            Import = import;
            Vm = new NotesToolViewModel(store, TimeSpan.FromHours(1), importService: import);
            Wait(Vm.InitializeAsync());
            View = new NotesToolView { DataContext = Vm };
            Window = new Window { Content = View, Width = width, Height = height, Left = -10000, Top = -10000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            Window.Show();
            Window.Activate();
            Drain();
        }

        public FakeImport Import { get; }
        public NotesToolViewModel Vm { get; }
        public NotesToolView View { get; }
        public Window Window { get; }
        public Button ImportButton => (Button)View.FindName("NotesImportMarkdownButton");
        public Button SettingsButton => (Button)View.FindName("NotesSettingsButton");
        public FrameworkElement ActionsRegion => (FrameworkElement)View.FindName("NotesSettingsRegion");
        public ScrollViewer List => (ScrollViewer)View.FindName("NotesListScrollViewer");

        public IReadOnlyList<NoteRichTextEditor> Editors =>
            NotesOverviewTests.Descendants(View).OfType<NoteRichTextEditor>().Where(editor => editor.IsVisible).ToList();

        /// <summary>Import Markdown… as a pointer click runs it (the button's own click, then its command), to the end.</summary>
        public void ClickImport()
        {
            if (!Vm.IsMenuOpen) { Vm.IsMenuOpen = true; Drain(); }
            Assert.True(ImportButton.IsVisible && ImportButton.IsEnabled, "Import Markdown… is there to click");
            var picks = Import.PickCount;
            ((IInvokeProvider)new ButtonAutomationPeer(ImportButton).GetPattern(PatternInterface.Invoke)).Invoke(); // posted, like a click
            WaitUntil(() => Import.PickCount > picks);
            WaitUntil(() => !Vm.ImportMarkdownCommand.IsRunning);
            Drain();
            Drain();
        }

        public void Drain()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Window.UpdateLayout();
        }

        public void Dispose() => Window.Close();
    }

    /// <summary>File work and the import's worker continue on this dispatcher, so pump it instead of blocking.</summary>
    internal static void Wait(Task task)
    {
        WaitUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    internal static void WaitUntil(Func<bool> condition, double seconds = 15)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed.TotalSeconds < seconds, "timed out");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static NoteDocument Existing(string text = "An existing note") => new()
    {
        Id = Guid.NewGuid(),
        Title = "Existing",
        HasManualTitle = true,
        CreatedAt = DateTimeOffset.Now.AddDays(-1),
        UpdatedAt = DateTimeOffset.Now.AddDays(-1),
        Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = text }])
    };

    /// <summary>A real notes.json with one existing note, and the folder the Markdown files live in.</summary>
    private JsonNotesStore SeedStore(NoteDocument existing)
    {
        var store = new JsonNotesStore(NotesPath);
        Wait(store.SaveAsync(new NotesStorageState { Notes = [existing], LastOpenedNoteId = existing.Id }));
        return store;
    }

    private string MarkdownFile(string name, string markdown) => MarkdownFile(name, Encoding.UTF8.GetBytes(markdown));

    private string MarkdownFile(string name, byte[] bytes)
    {
        var path = Path.Combine(FilesDirectory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static TextNoteBlock FirstText(NoteDocument note) => note.Blocks.OfType<TextNoteBlock>().First();

    private static Run RunWith(NoteRichTextEditor editor, string text) =>
        editor.Document.Blocks.OfType<Paragraph>().SelectMany(paragraph => paragraph.Inlines.OfType<Run>()).First(run => run.Text.Contains(text, StringComparison.Ordinal));

    // ------------------------------------------------------------------ the action

    [Fact]
    public void ImportMarkdown_IsOneRowOfTheOverviewsActions_AboveSettings_OutsideTheList() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Vm.IsMenuOpen = true;
        h.Drain();

        Assert.True(h.ImportButton.IsVisible);
        Assert.True(h.ActionsRegion.IsAncestorOf(h.ImportButton));
        Assert.False(h.List.IsAncestorOf(h.ImportButton));
        Assert.Equal("Import Markdown or HTML", AutomationProperties.GetName(h.ImportButton)); // N14: one import for both
        Assert.Contains(NotesOverviewTests.Descendants(h.ImportButton).OfType<TextBlock>(), text => text.Text == "Import Markdown or HTML…");
        var import = h.ImportButton.TransformToAncestor(h.View).TransformBounds(new Rect(h.ImportButton.RenderSize));
        var settings = h.SettingsButton.TransformToAncestor(h.View).TransformBounds(new Rect(h.SettingsButton.RenderSize));
        Assert.True(import.Bottom <= settings.Top + 0.5, $"{import} above {settings}");
        Assert.Equal(settings.Height, import.Height, 1);  // the same kind of row
        Assert.Equal(settings.Left, import.Left, 1);
        using var overview = new NotesOverviewTests.Overview(3);
        NotesOverviewTests.AssertThreeRegions(overview); // search, list, actions: still three regions
    });

    [Fact]
    public void Cancelling_ThePicker_ChangesNothing() => WpfTestApplication.Run(() =>
    {
        var existing = Existing();
        using var h = new Harness(SeedStore(existing), new FakeImport());
        var saved = File.ReadAllBytes(NotesPath);

        h.ClickImport(); // the picker returns nothing: cancelled

        Assert.Equal(1, h.Import.PickCount);
        Assert.Single(h.Vm.Notes);
        Assert.Equal(existing.Id, h.Vm.ActiveNote!.Id);
        Assert.Empty(h.Import.Failures);
        Assert.True(h.Vm.IsMenuOpen); // still in the overview, as it was
        Assert.Equal(saved, File.ReadAllBytes(NotesPath));
    });

    // ------------------------------------------------------------------ the new note

    [Fact]
    public void Importing_CreatesOneNewActiveNote_TitledByItsHeading_ShownFormatted() => WpfTestApplication.Run(() =>
    {
        var existing = Existing();
        using var h = new Harness(SeedStore(existing), new FakeImport());
        var path = MarkdownFile("Sample notes.md", Sample);
        h.Import.Picks.Enqueue(path);

        h.ClickImport();

        Assert.Empty(h.Import.Failures);
        Assert.Equal(2, h.Vm.Notes.Count);
        var note = h.Vm.ActiveNote!;
        Assert.NotEqual(existing.Id, note.Id);
        Assert.Contains(note, h.Vm.Notes);
        Assert.False(note.IsTemporary);
        Assert.False(note.HasManualTitle);
        Assert.Equal("Imported heading", note.Title);
        Assert.Equal("Imported heading", h.Vm.ActiveTitle);
        Assert.False(h.Vm.IsMenuOpen);        // the new note is open, the overview closed
        Assert.False(h.Vm.IsSettingsPage);
        Assert.Equal("An existing note", FirstText(h.Vm.Notes.Single(item => item.Id == existing.Id)).Text); // untouched

        // An ordinary note: text blocks with Notes formatting, shown by the rich editor.
        var block = Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks));
        var editor = Assert.Single(h.Editors);
        Assert.Same(block, editor.DataContext);
        Assert.Equal(FontWeights.Bold, RunWith(editor, "bold words").FontWeight);
        Assert.Equal(FontStyles.Italic, RunWith(editor, "italic words").FontStyle);
        Assert.Equal(FontWeights.Bold, RunWith(editor, "Imported heading").FontWeight);
        Assert.True(RunWith(editor, "Imported heading").FontSize > RunWith(editor, "Some").FontSize + 2);
        Assert.Single(editor.FormulaElements);
        Assert.Equal("E=mc^2", editor.FormulaElements.Single().Latex);
        Assert.Contains("• first item", MarkdownNoteConverterTests.Visible(block));
        output.WriteLine($"formatting rebuilds while opening: {editor.FormattingRebuilds}");
        Assert.True(editor.FormattingRebuilds <= 1, $"presented once: {editor.FormattingRebuilds}");
    });

    [Fact]
    public void TheImportedNote_IsEditable_FormattingTypingUndoRedoAndTitle() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("Sample notes.md", Sample));
        h.ClickImport();
        var note = h.Vm.ActiveNote!;
        var block = FirstText(note);
        var editor = Assert.Single(h.Editors);
        h.Window.Activate();
        editor.Focus();
        h.Drain();
        Assert.True(editor.IsKeyboardFocusWithin);

        // The imported bold reads as bold, as the toolbar shows it.
        var bold = block.Text.IndexOf("bold words", StringComparison.Ordinal);
        editor.Select(bold, "bold words".Length);
        h.Drain();
        Assert.True(editor.GetFormattingState().Bold);

        // Formatting it like any text, and undo / redo.
        Assert.True(editor.ToggleBold());
        h.Drain();
        Assert.False(TextBlockFormatting.Resolve(block).StyleAt(bold).Bold);
        ApplicationCommands.Undo.Execute(null, editor);
        h.Drain();
        Assert.True(TextBlockFormatting.Resolve(block).StyleAt(bold).Bold);
        ApplicationCommands.Redo.Execute(null, editor);
        h.Drain();
        Assert.False(TextBlockFormatting.Resolve(block).StyleAt(bold).Bold);
        ApplicationCommands.Undo.Execute(null, editor);
        h.Drain();
        Assert.True(TextBlockFormatting.Resolve(block).StyleAt(bold).Bold);

        // Typing into it: the first line is the automatic title, so the title follows.
        var headingEnd = "Imported heading".Length;
        editor.Select(headingEnd, 0);
        h.Drain();
        foreach (var character in " edited")
        {
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, character.ToString()));
            h.Drain();
        }

        Assert.StartsWith("Imported heading edited\n", block.Text);
        Assert.True(TextBlockFormatting.Resolve(block).StyleAt(headingEnd + 1).Bold); // typed text takes the heading's style
        Wait(h.Vm.SaveNowAsync());
        Assert.Equal("Imported heading edited", h.Vm.ActiveTitle);
        Assert.Contains("$E=mc^2$", block.Text); // the formula is still a formula

        // Renaming it like any note.
        h.Vm.BeginRenameCommand.Execute(note);
        h.Vm.RenameText = "Renamed import";
        Wait(h.Vm.SaveRenameCommand.ExecuteAsync(null));
        Assert.Equal("Renamed import", note.Title);
        Assert.True(note.HasManualTitle);
    });

    [Fact]
    public void TheImportedNote_SurvivesARestart_InTheCurrentFormat_WithNoCopyOfTheFile() => WpfTestApplication.Run(() =>
    {
        var path = MarkdownFile("Sample notes.md", Sample);
        Guid id;
        TextNoteBlock imported;
        using (var h = new Harness(SeedStore(Existing()), new FakeImport()))
        {
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            h.Import.Picks.Enqueue(path);
            h.ClickImport();
            id = h.Vm.ActiveNote!.Id;
            imported = FirstText(h.Vm.ActiveNote);
        }

        // The file: exactly as it was. The store: only notes.json, nothing Markdown in it.
        Assert.Equal(Encoding.UTF8.GetBytes(Sample), File.ReadAllBytes(path));
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(path));
        Assert.Equal(["notes.json"], Directory.GetFiles(StoreDirectory).Select(Path.GetFileName));
        var json = File.ReadAllText(NotesPath);
        Assert.DoesNotContain("**bold words**", json);
        Assert.DoesNotContain("# Imported heading", json);
        Assert.DoesNotContain("Sample notes.md", json);
        Assert.DoesNotContain(FilesDirectory.Replace(@"\", @"\\"), json);
        Assert.Equal(NotesFormat.Current.ToString(), (string?)JsonNode.Parse(json)![NotesFormat.PropertyName]);

        // A new session reads it back as it was, and shows it formatted.
        using var restarted = new Harness(new JsonNotesStore(NotesPath), new FakeImport());
        var note = restarted.Vm.Notes.Single(item => item.Id == id);
        var block = FirstText(note);
        Assert.Equal(imported.Text, block.Text);
        Assert.Equal(imported.Formatting!.Marks, block.Formatting!.Marks);
        Assert.Equal("Imported heading", note.Title);
        Assert.Equal(id, restarted.Vm.ActiveNote!.Id); // it was the last note open
        Assert.Equal(FontWeights.Bold, RunWith(Assert.Single(restarted.Editors), "bold words").FontWeight);
    });

    [Fact]
    public void TheImportedNote_IsFoundByItsText_NotByMarkdownSyntax() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("Sample notes.md", Sample));
        h.ClickImport();
        var note = h.Vm.ActiveNote!;

        h.Vm.SearchQuery = "bold words and italic";
        Assert.Contains(note, h.Vm.FilteredNotes);
        h.Vm.SearchQuery = "second item";
        Assert.Contains(note, h.Vm.FilteredNotes);
        h.Vm.SearchQuery = "**bold";
        Assert.DoesNotContain(note, h.Vm.FilteredNotes);
        h.Vm.SearchQuery = "](https";
        Assert.DoesNotContain(note, h.Vm.FilteredNotes);
    });

    [Fact]
    public void ImportedFormulas_InTablesHebrewAndDisplayMath_AreDrawnNatively() => WpfTestApplication.Run(() =>
    {
        // N8A: \dfrac, \dbinom, \qquad, \Big … through the real Notes renderers, in the view.
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("formulas.md", """
            <div dir="rtl" align="right">

            # נוסחאות

            | מה קורה | נוסחה |
            |---|---|
            | מסדרים $n$ עצמים, וחלקם זהים | $\dfrac{n!}{n_1!\,n_2!\cdots n_r!}$ |
            | בוחרים $r$ מתוך $n$ | $\dbinom{n}{r}=\dfrac{n!}{r!\,(n-r)!}$ |

            $$(A\cup B)^C=A^C\cap B^C\qquad\text{(אף אחד לא קרה)}$$

            $$Var(aX+b)=E\Big[\big(aX+b-(aE[X]+b)\big)^2\Big]=a^2Var(X)$$

            </div>
            """));

        h.ClickImport();

        var note = h.Vm.ActiveNote!;
        Assert.Equal(2, note.Blocks.OfType<FormulaNoteBlock>().Count());
        var inline = h.Editors.SelectMany(editor => editor.FormulaElements).ToList();
        Assert.Equal(5, inline.Count);
        Assert.All(inline, formula => Assert.True(formula.Rendered.IsRendered, $"{formula.Latex}: {formula.Rendered.Detail}"));
        var display = NotesOverviewTests.Descendants(h.View).OfType<FloatingTools.App.Controls.FormulaView>().Where(view => view.IsVisible).ToList();
        Assert.Equal(2, display.Count);
        Assert.All(display, view => Assert.False(view.HasRenderError, $"{view.Source}: {view.RenderMessage}"));
        Assert.Contains(display, view => view.Source.Contains(@"\Big[", StringComparison.Ordinal)); // shown as written
    });

    // ------------------------------------------------------------------ failures and edge cases

    [Fact]
    public void AFileThatCannotBeImported_ChangesNothing_AndSaysWhy() => WpfTestApplication.Run(() =>
    {
        var existing = Existing();
        using var h = new Harness(SeedStore(existing), new FakeImport());
        var saved = File.ReadAllBytes(NotesPath);
        byte[] broken = [0x23, 0x20, 0xF9, 0xEC, 0xE5, 0xED]; // "# שלום" in Windows-1255
        var brokenPath = MarkdownFile("legacy.md", broken);
        var hugePath = Path.Combine(FilesDirectory, "huge.md");
        using (var stream = new FileStream(hugePath, FileMode.CreateNew)) stream.SetLength(MarkdownImport.MaximumBytes + 1);
        h.Import.Picks.Enqueue(brokenPath);
        h.Import.Picks.Enqueue(Path.Combine(FilesDirectory, "deleted meanwhile.md"));
        h.Import.Picks.Enqueue(hugePath);

        h.ClickImport();
        h.ClickImport();
        h.ClickImport();

        Assert.Equal(
            ["legacy.md", "deleted meanwhile.md", "huge.md"],
            h.Import.Failures.Select(failure => failure.File));
        Assert.Contains("UTF-8", h.Import.Failures[0].Reason);
        Assert.Contains("could not be found", h.Import.Failures[1].Reason);
        Assert.Contains("too large", h.Import.Failures[2].Reason);
        Assert.Single(h.Vm.Notes);
        Assert.Equal(existing.Id, h.Vm.ActiveNote!.Id);
        Assert.Equal(saved, File.ReadAllBytes(NotesPath));
        Assert.Equal(broken, File.ReadAllBytes(brokenPath));
    });

    [Fact]
    public void AnEmptyFile_BecomesAnEditableNoteNamedAfterTheFile() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("Empty draft.md", "  \r\n\r\n  "));

        h.ClickImport();

        var note = h.Vm.ActiveNote!;
        Assert.Equal(2, h.Vm.Notes.Count);
        Assert.Equal("Empty draft", note.Title);
        Assert.True(note.HasManualTitle);
        var editor = Assert.Single(h.Editors);
        h.Window.Activate();
        editor.Focus();
        h.Drain();
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, editor, "x"));
        h.Drain();
        Assert.Equal("x", FirstText(note).Text);
        Wait(h.Vm.SaveNowAsync());
        Assert.Equal("Empty draft", h.Vm.ActiveTitle);
    });

    [Fact]
    public void MixedDirections_ShowEachPartInItsOwnDirection() => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("mixed.md", "# כותרת\n\nשלום **עולם**\n\nAn English paragraph."));

        h.ClickImport();

        var editors = h.Editors;
        Assert.Equal(2, editors.Count);
        Assert.Equal(FlowDirection.RightToLeft, editors[0].FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, editors[1].FlowDirection);
        Assert.Equal("כותרת", h.Vm.ActiveTitle);
    });

    [Fact]
    public void TheNotesDefaults_StyleTheImportedText_HeadingsScaleFromThem() => WpfTestApplication.Run(() =>
    {
        using var defaults = new NotesDefaultsScope("Georgia", 14);
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("Sample notes.md", Sample));

        h.ClickImport();

        var block = FirstText(h.Vm.ActiveNote!);
        var formatting = TextBlockFormatting.Resolve(block);
        Assert.Equal(NoteHeadingStyle.PointsFor(1, 14), formatting.StyleAt(0).Points);
        var body = block.Text.IndexOf("Some", StringComparison.Ordinal);
        Assert.Null(formatting.StyleAt(body).Points);  // no size of its own: it follows the defaults
        Assert.Null(formatting.StyleAt(body).Family);
        var run = RunWith(Assert.Single(h.Editors), "Some");
        Assert.StartsWith("Georgia", run.FontFamily.Source); // the Notes default family (with the editor's fallback)
        Assert.Equal(NoteFontSizes.ToDips(14), run.FontSize, 2);
    });

    [Fact]
    public void ANewerFormatThatIsReadOnly_CannotImport() => WpfTestApplication.Run(() =>
    {
        var existing = Existing();
        using var h = new Harness(new MemoryStore(new NotesStorageState { Notes = [existing], LastOpenedNoteId = existing.Id, IsReadOnlyFutureFormat = true }), new FakeImport());
        h.Import.Picks.Enqueue(MarkdownFile("x.md", "text"));
        h.Vm.IsMenuOpen = true;
        h.Drain();

        Assert.False(h.ImportButton.IsEnabled);
        Wait(h.Vm.ImportMarkdownCommand.ExecuteAsync(null));
        Assert.Equal(0, h.Import.PickCount);
        Assert.Single(h.Vm.Notes);
    });

    // ------------------------------------------------------------------ performance

    [Theory]
    [InlineData(20)]    // small:  ~4 KB
    [InlineData(300)]   // medium: ~60 KB
    [InlineData(1500)]  // large:  ~300 KB
    [InlineData(2500)]  // near the limit: ~500 KB
    public void ImportingAndOpening_StaysResponsive(int sections) => WpfTestApplication.Run(() =>
    {
        using var h = new Harness(SeedStore(Existing()), new FakeImport());
        var markdown = MarkdownNoteConverterTests.LargeMarkdown(sections);
        h.Import.Picks.Enqueue(MarkdownFile("large.md", markdown));

        // The longest the UI thread is ever busy in one go, while the import runs.
        var longest = TimeSpan.Zero;
        var last = Stopwatch.StartNew();
        var probe = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(5) };
        probe.Tick += (_, _) =>
        {
            if (last.Elapsed > longest) longest = last.Elapsed;
            last.Restart();
        };
        var total = Stopwatch.StartNew();
        probe.Start();
        h.ClickImport();
        probe.Stop();
        total.Stop();

        var editors = h.Editors;
        var rebuilds = editors.Sum(editor => editor.FormattingRebuilds);
        output.WriteLine($"{Encoding.UTF8.GetByteCount(markdown) / 1024} KB, {sections} sections: import + open {total.ElapsedMilliseconds} ms, longest UI stall {longest.TotalMilliseconds:0} ms, {editors.Count} text blocks, rebuilds {rebuilds}");
        var note = h.Vm.ActiveNote!;
        Assert.Equal(note.Blocks.Count, editors.Count);
        Assert.Contains($"Section {sections - 1}", note.Blocks.OfType<TextNoteBlock>().Last().Text);
        Assert.Equal(0, rebuilds); // converted first, then presented once: no per-run restyling
        Assert.True(total.Elapsed < TimeSpan.FromSeconds(sections >= 1000 ? 15 : 5), $"{total.ElapsedMilliseconds} ms");
    });

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
