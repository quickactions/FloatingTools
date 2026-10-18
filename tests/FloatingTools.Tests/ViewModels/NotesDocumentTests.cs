using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// N9: a note owns a PDF — copied in, shown as a document block, opened externally only on
/// request (from the Notes copy, never the original), removed and brought back by undo, kept
/// while anything may still need it. Real stores in a temp folder; the picker and the
/// launcher are a test double (no dialog, no PDF viewer).
/// </summary>
public sealed class NotesDocumentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"notes-n9-vm-{Guid.NewGuid():N}");

    public NotesDocumentTests()
    {
        Directory.CreateDirectory(Sources);
        Directory.CreateDirectory(Assets);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string NotesPath => Path.Combine(_root, "notes.json");
    private string Assets => Path.Combine(_root, "notes-assets");
    private string Sources => Path.Combine(_root, "downloads");

    internal sealed class FakeDocuments : INoteDocumentService
    {
        public Queue<string?> Picks { get; } = new();
        public TaskCompletionSource? PickGate { get; set; }
        public int PickCount { get; private set; }
        public List<string> Opened { get; } = [];
        public List<string> Problems { get; } = [];
        public NoteDocumentLaunchResult Result { get; set; } = NoteDocumentLaunchResult.Opened;

        public async Task<string?> PickPdfAsync(CancellationToken cancellationToken = default)
        {
            PickCount++;
            if (PickGate is { } gate) await gate.Task;
            return Picks.Count > 0 ? Picks.Dequeue() : null;
        }

        public Task<NoteDocumentLaunchResult> OpenAsync(string path, CancellationToken cancellationToken = default)
        {
            Opened.Add(path);
            return Task.FromResult(Result);
        }

        public void ShowProblem(string message) => Problems.Add(message);
    }

    private async Task<(NotesToolViewModel Vm, FakeDocuments Documents)> CreateAsync(NotesStorageState? seed = null, INotesStore? store = null)
    {
        var json = new JsonNotesStore(NotesPath);
        if (seed is not null) await json.SaveAsync(seed);
        var assets = new NotesAssetStore(Assets);
        var documents = new FakeDocuments();
        var vm = new NotesToolViewModel(store ?? json, TimeSpan.FromHours(1),
            imageStore: new LocalNotesImageStore(assets),
            documentStore: new LocalNotesDocumentStore(assets),
            documentService: documents);
        await vm.InitializeAsync();
        return (vm, documents);
    }

    private string Pdf(string name, string marker = "content")
    {
        var path = Path.Combine(Sources, name);
        File.WriteAllBytes(path, NotesAssetStoreTests.PdfBytes(100, marker));
        return path;
    }

    private string[] StoredAssets() => Directory.GetFiles(Assets).Select(Path.GetFileName).ToArray()!;

    private static NotesImageInsertionTarget AtEnd => new NotesImageInsertionTarget.Boundary(null);

    private async Task<(NotesToolViewModel Vm, FakeDocuments Documents, DocumentNoteBlock Document, string Source)> WithDocumentAsync(string name = "Lecture.pdf")
    {
        var (vm, documents) = await CreateAsync();
        var source = Pdf(name);
        documents.Picks.Enqueue(source);
        var document = await vm.AddPdfDocumentAsync(AtEnd);
        Assert.NotNull(document);
        return (vm, documents, document!, source);
    }

    // ------------------------------------------------------------------ adding

    [Fact]
    public async Task CancellingThePicker_ChangesNothing()
    {
        var (vm, documents) = await CreateAsync();
        var before = vm.ActiveBlocks.ToList();

        var document = await vm.AddPdfDocumentAsync(AtEnd);

        Assert.Null(document);
        Assert.Equal(1, documents.PickCount);
        Assert.Equal(before, vm.ActiveBlocks);
        Assert.Empty(StoredAssets());
        Assert.Empty(documents.Problems);
    }

    [Fact]
    public async Task AddingAPdf_CopiesIt_AndAddsOneDocumentBlock()
    {
        var (vm, documents, document, source) = await WithDocumentAsync("Lecture.pdf");

        Assert.Single(vm.ActiveBlocks.OfType<DocumentNoteBlock>());
        Assert.Equal("Lecture.pdf", document.FileName);
        Assert.Equal("Lecture.pdf", document.DisplayName);
        Assert.Equal(DocumentNoteBlock.PdfKind, document.Kind);
        Assert.Equal(new FileInfo(source).Length, document.Size);
        Assert.True(document.IsAvailable);
        Assert.Equal(Path.Combine(Assets, document.AssetFileName), document.AssetPath);
        Assert.Equal([document.AssetFileName], StoredAssets());
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(document.AssetPath));
        Assert.True(File.Exists(source)); // copied, never moved
        Assert.Same(document, vm.SelectedDocumentBlock);
        Assert.Empty(documents.Opened); // adding never opens
    }

    [Fact]
    public async Task TheBlockGoesWhereItWasAsked()
    {
        var (vm, documents) = await CreateAsync();
        var text = vm.ActiveBlocks.OfType<TextNoteBlock>().First();
        text.Text = "before after";
        documents.Picks.Enqueue(Pdf("middle.pdf"));
        documents.Picks.Enqueue(Pdf("first.pdf"));

        var middle = await vm.AddPdfDocumentAsync(new NotesImageInsertionTarget.Text(text, "before".Length, 0));
        var first = await vm.AddPdfDocumentAsync(new NotesImageInsertionTarget.Boundary(vm.ActiveBlocks[0]));

        var blocks = vm.ActiveBlocks.ToList();
        Assert.Same(first, blocks[0]);
        Assert.Equal("before", Assert.IsType<TextNoteBlock>(blocks[1]).Text);
        Assert.Same(middle, blocks[2]);
        Assert.Equal(" after", Assert.IsType<TextNoteBlock>(blocks[3]).Text);
    }

    [Fact]
    public async Task TheSameFileTwice_GivesTwoBlocksWithTheirOwnCopies()
    {
        var (vm, documents) = await CreateAsync();
        documents.Picks.Enqueue(Pdf("lecture.pdf", "one"));
        var first = await vm.AddPdfDocumentAsync(AtEnd);
        documents.Picks.Enqueue(Pdf("lecture.pdf", "two"));
        var second = await vm.AddPdfDocumentAsync(AtEnd);

        Assert.NotEqual(first!.AssetFileName, second!.AssetFileName);
        Assert.Equal(2, StoredAssets().Length);
        Assert.Contains("one", Encoding.ASCII.GetString(File.ReadAllBytes(first.AssetPath)));
        Assert.Contains("two", Encoding.ASCII.GetString(File.ReadAllBytes(second.AssetPath)));
    }

    [Fact]
    public async Task AFileThatCannotBeAdded_ChangesNothing_AndSaysWhy()
    {
        var (vm, documents) = await CreateAsync();
        var before = vm.ActiveBlocks.ToList();
        var fake = Path.Combine(Sources, "fake.pdf");
        File.WriteAllText(fake, "not a pdf");
        documents.Picks.Enqueue(fake);
        documents.Picks.Enqueue(Path.Combine(Sources, "deleted meanwhile.pdf"));

        Assert.Null(await vm.AddPdfDocumentAsync(AtEnd));
        Assert.Null(await vm.AddPdfDocumentAsync(AtEnd));

        Assert.Equal(before, vm.ActiveBlocks);
        Assert.Empty(StoredAssets());
        Assert.Equal(2, documents.Problems.Count);
        Assert.Contains("fake.pdf", documents.Problems[0]);
        Assert.Contains("not a PDF", documents.Problems[0]);
        Assert.Contains("could not be found", documents.Problems[1]);
    }

    [Fact]
    public async Task ReadOnlyNotes_CannotAddDocuments()
    {
        var note = new NoteDocument { Id = Guid.NewGuid(), Title = "Newer", Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = "x" }]) };
        var (vm, documents) = await CreateAsync(store: new MemoryStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id, IsReadOnlyFutureFormat = true }));
        documents.Picks.Enqueue(Pdf("a.pdf"));

        Assert.Null(await vm.AddPdfDocumentAsync(AtEnd));
        Assert.Equal(0, documents.PickCount);
        Assert.Empty(StoredAssets());
    }

    [Fact]
    public async Task ASecondRequestWhileAddingIsIgnored()
    {
        var (vm, documents) = await CreateAsync();
        documents.PickGate = new TaskCompletionSource();
        documents.Picks.Enqueue(Pdf("a.pdf"));
        documents.Picks.Enqueue(Pdf("b.pdf"));

        var first = vm.AddPdfDocumentAsync(AtEnd);
        Assert.True(vm.IsAddingDocument);
        var second = await vm.AddPdfDocumentAsync(AtEnd);
        documents.PickGate.SetResult();

        Assert.Null(second);
        Assert.NotNull(await first);
        Assert.Equal(1, documents.PickCount);
        Assert.Single(vm.ActiveBlocks.OfType<DocumentNoteBlock>());
        Assert.Single(StoredAssets());
        Assert.False(vm.IsAddingDocument);
    }

    // ------------------------------------------------------------------ opening

    [Fact]
    public async Task OpenExternally_OpensTheNotesCopy_NeverTheOriginal()
    {
        var (vm, documents, document, source) = await WithDocumentAsync();
        File.Delete(source); // the original is gone: the note does not need it

        Assert.True(await vm.OpenDocumentExternallyAsync(document));

        var opened = Assert.Single(documents.Opened);
        Assert.Equal(Path.Combine(Assets, document.AssetFileName), opened);
        Assert.NotEqual(source, opened);
        Assert.Empty(documents.Problems);
    }

    [Fact]
    public async Task AMissingCopy_IsShownUnavailable_NothingIsLaunched_TheBlockStays()
    {
        var (vm, documents, document, _) = await WithDocumentAsync();
        File.Delete(document.AssetPath);

        Assert.False(await vm.OpenDocumentExternallyAsync(document));

        Assert.Empty(documents.Opened);
        Assert.False(document.IsAvailable);
        Assert.Equal("Document unavailable", document.StatusText);
        Assert.Contains(document, vm.ActiveBlocks);
        Assert.Contains("not available", Assert.Single(documents.Problems));
    }

    [Theory]
    [InlineData(NoteDocumentLaunchResult.NoHandler, "No app is set to open PDF files")]
    [InlineData(NoteDocumentLaunchResult.Failed, "Windows could not open")]
    public async Task ALaunchThatDoesNotWork_IsToldBriefly(NoteDocumentLaunchResult result, string message)
    {
        var (vm, documents, document, _) = await WithDocumentAsync();
        documents.Result = result;

        Assert.False(await vm.OpenDocumentExternallyAsync(document));

        Assert.Contains(message, Assert.Single(documents.Problems));
    }

    [Fact]
    public async Task ATamperedAssetName_NeverResolvesOutsideTheStore()
    {
        var outside = Pdf("outside.pdf");
        var note = new NoteDocument
        {
            Id = Guid.NewGuid(),
            Title = "Tampered",
            HasManualTitle = true,
            Blocks = new ObservableCollection<NoteBlock>([new DocumentNoteBlock { AssetFileName = @"..\downloads\outside.pdf", FileName = "outside.pdf" }])
        };
        var (vm, documents) = await CreateAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });
        var document = vm.ActiveBlocks.OfType<DocumentNoteBlock>().Single();

        Assert.False(document.IsAvailable);
        Assert.Equal(string.Empty, document.AssetPath);
        Assert.False(await vm.OpenDocumentExternallyAsync(document));
        Assert.Empty(documents.Opened);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task LoadingAndRestarting_NeverLaunchesAnything()
    {
        var (vm, documents, document, _) = await WithDocumentAsync();
        await vm.SaveNowAsync();

        var (restarted, restartedDocuments) = await CreateAsync();

        Assert.Empty(documents.Opened);
        Assert.Empty(restartedDocuments.Opened);
        Assert.Equal(0, restartedDocuments.PickCount);
        Assert.Contains(restarted.Notes.SelectMany(note => note.Blocks).OfType<DocumentNoteBlock>(), block => block.AssetFileName == document.AssetFileName);
    }

    // ------------------------------------------------------------------ persistence

    [Fact]
    public async Task TheBlock_SurvivesARestart_WithoutTheOriginal_AndWithoutAnyPath()
    {
        var (vm, _, document, source) = await WithDocumentAsync("סיכום Lecture 3.pdf");
        await vm.SaveNowAsync();
        File.Delete(source);

        var json = await File.ReadAllTextAsync(NotesPath);
        var saved = JsonNode.Parse(json)!["notes"]![0]!["blocks"]!.AsArray().Single(block => (string?)block!["$type"] == "document")!;
        Assert.Equal(document.AssetFileName, (string?)saved["assetFileName"]);
        Assert.Equal("סיכום Lecture 3.pdf", (string?)saved["fileName"]);
        Assert.Equal("pdf", (string?)saved["kind"]);
        Assert.Equal(document.Size, (long?)saved["size"]);
        foreach (var transient in new[] { "assetPath", "isAvailable", "isSelected" }) Assert.Null(saved[transient]);
        Assert.DoesNotContain(Sources.Replace(@"\", @"\\"), json);
        Assert.DoesNotContain(Assets.Replace(@"\", @"\\"), json);
        Assert.Equal(NotesFormat.Current.ToString(), (string?)JsonNode.Parse(json)![NotesFormat.PropertyName]);
        Assert.Equal("1.2", NotesFormat.Current.ToString()); // N9 is additive: no format bump

        var (restarted, _) = await CreateAsync();
        var loaded = restarted.Notes.SelectMany(note => note.Blocks).OfType<DocumentNoteBlock>().Single();
        Assert.Equal(document.AssetFileName, loaded.AssetFileName);
        Assert.Equal("סיכום Lecture 3.pdf", loaded.DisplayName);
        Assert.True(loaded.IsAvailable);
        Assert.Equal(Directory.GetFiles(_root).Select(Path.GetFileName).Order(), new[] { "notes.json" }); // no backup, no copy of the source
    }

    [Fact]
    public async Task PropertiesOfANewerBuild_OnADocumentBlock_SurviveLoadAndSave()
    {
        var assetName = $"{Guid.NewGuid():N}.pdf";
        await File.WriteAllBytesAsync(Path.Combine(Assets, assetName), NotesAssetStoreTests.PdfBytes());
        await File.WriteAllTextAsync(NotesPath, $$"""
            { "formatVersion": "1.2", "notes": [ { "id": "{{Guid.NewGuid()}}", "title": "Future", "hasManualTitle": true,
              "createdAt": "2026-10-18T10:00:00+00:00", "updatedAt": "2026-10-18T10:00:00+00:00",
              "blocks": [ { "$type": "document", "id": "{{Guid.NewGuid()}}", "assetFileName": "{{assetName}}", "fileName": "a.pdf",
                            "kind": "pdf", "size": 10, "readerState": { "page": 7 } } ] } ] }
            """);

        var (vm, _) = await CreateAsync();
        var document = vm.Notes.SelectMany(note => note.Blocks).OfType<DocumentNoteBlock>().Single();
        Assert.True(document.ExtensionData!.ContainsKey("readerState"));
        await vm.SaveNowAsync();
        var store = new JsonNotesStore(NotesPath);
        await store.SaveAsync(await store.LoadAsync());

        Assert.Equal(7, (int?)JsonNode.Parse(await File.ReadAllTextAsync(NotesPath))!["notes"]![0]!["blocks"]![0]!["readerState"]!["page"]);
    }

    // ------------------------------------------------------------------ removing, undo, cleanup

    [Fact]
    public async Task Removing_KeepsTheCopyForUndo_UndoAndRedoWork()
    {
        var (vm, _, document, _) = await WithDocumentAsync();
        var asset = document.AssetPath;

        await vm.DeleteDocumentAsync(document);
        Assert.DoesNotContain(vm.ActiveBlocks, block => block is DocumentNoteBlock);
        Assert.True(File.Exists(asset)); // undo still refers to it

        await vm.UndoDocumentOperationAsync();
        var restored = Assert.Single(vm.ActiveBlocks.OfType<DocumentNoteBlock>());
        Assert.Equal(document.AssetFileName, restored.AssetFileName);
        Assert.True(restored.IsAvailable);
        Assert.True(File.Exists(asset));

        await vm.RedoDocumentOperationAsync();
        Assert.DoesNotContain(vm.ActiveBlocks, block => block is DocumentNoteBlock);
        Assert.True(File.Exists(asset)); // undo can still bring it back
    }

    [Fact]
    public async Task DeletingTheNote_RemovesTheCopyWhenNothingElseNeedsIt()
    {
        var (vm, _, document, _) = await WithDocumentAsync();
        var asset = document.AssetPath;
        var note = vm.ActiveNote!;

        await vm.DeleteNoteCommand.ExecuteAsync(note);

        Assert.DoesNotContain(note, vm.Notes);
        Assert.False(File.Exists(asset));
    }

    [Fact]
    public async Task SelectingOrCheckingADocument_IsNotAnEdit()
    {
        var (vm, _, document, _) = await WithDocumentAsync();
        await vm.SaveNowAsync();
        var note = vm.ActiveNote!;
        var updated = note.UpdatedAt;

        vm.SelectDocument(null);
        vm.SelectDocument(document);
        await vm.OpenDocumentExternallyAsync(document); // re-checks availability

        Assert.Equal(updated, note.UpdatedAt);
    }

    [Fact]
    public async Task ACopyAnotherNoteStillUses_IsKept()
    {
        var (vm, _, document, _) = await WithDocumentAsync();
        var asset = document.AssetPath;
        var first = vm.ActiveNote!;
        await vm.NewNoteCommand.ExecuteAsync(null);
        var second = vm.ActiveNote!;
        second.Blocks.Add(new DocumentNoteBlock { AssetFileName = document.AssetFileName, FileName = "Lecture.pdf" });

        await vm.DeleteNoteCommand.ExecuteAsync(first);

        Assert.True(File.Exists(asset));
    }

    [Fact]
    public async Task ACopyThatDataOfANewerBuildMentions_IsKept()
    {
        var (vm, _, document, _) = await WithDocumentAsync();
        var asset = document.AssetPath;
        var first = vm.ActiveNote!;
        await vm.NewNoteCommand.ExecuteAsync(null);
        using var unknown = JsonDocument.Parse($$"""{ "$type": "futureViewer", "id": "{{Guid.NewGuid()}}", "source": "{{document.AssetFileName}}" }""");
        vm.ActiveNote!.Blocks.Add(new UnknownNoteBlock(unknown.RootElement.Clone()));

        await vm.DeleteNoteCommand.ExecuteAsync(first);

        Assert.True(File.Exists(asset)); // a block this build cannot read may use it
    }

    // ------------------------------------------------------------------ title and search

    [Theory]
    [InlineData("Discrete Probability.pdf", "Discrete Probability")]
    [InlineData("סיכום Lecture 3.pdf", "סיכום Lecture 3")]
    public async Task ADocumentFirst_GivesTheNoteItsName(string fileName, string title)
    {
        var (vm, _, _, _) = await WithDocumentAsync(fileName);
        await vm.SaveNowAsync();

        Assert.Equal(title, vm.ActiveTitle);
        Assert.Equal(title, NoteTitlePolicy.AutomaticTitle(vm.ActiveNote!));
    }

    [Fact]
    public async Task AManualTitle_IsKept()
    {
        var (vm, documents) = await CreateAsync();
        vm.ActiveNote!.Title = "My own title";
        vm.ActiveNote.HasManualTitle = true;
        documents.Picks.Enqueue(Pdf("Discrete Probability.pdf"));

        await vm.AddPdfDocumentAsync(AtEnd);
        await vm.SaveNowAsync();

        Assert.Equal("My own title", vm.ActiveTitle);
    }

    [Fact]
    public async Task Search_FindsTheDocumentByName_NotByWhatIsInsideIt()
    {
        var (vm, documents) = await CreateAsync();
        documents.Picks.Enqueue(Pdf("Probability Lecture.pdf", marker: "zebracontent"));
        await vm.AddPdfDocumentAsync(AtEnd);
        var note = vm.ActiveNote!;
        await vm.SaveNowAsync();

        vm.SearchQuery = "probability";
        Assert.Contains(note, vm.FilteredNotes);
        vm.SearchQuery = "zebracontent";
        Assert.DoesNotContain(note, vm.FilteredNotes);
        vm.SearchQuery = Path.GetFileNameWithoutExtension(note.Blocks.OfType<DocumentNoteBlock>().Single().AssetFileName);
        Assert.DoesNotContain(note, vm.FilteredNotes); // the internal name is not searchable
    }

    [Fact]
    public async Task ANoteWithOnlyADocument_IsKept()
    {
        var (vm, _, document, _) = await WithDocumentAsync();

        Assert.True(NotesToolViewModel.ShouldPersist(vm.ActiveNote!));
    }

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);
        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
