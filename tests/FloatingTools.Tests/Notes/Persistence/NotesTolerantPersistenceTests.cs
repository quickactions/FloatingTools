using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Notes.Persistence.Migration;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.Notes.Persistence;

/// <summary>
/// N1: notes written by a newer FloatingTools keep what this build does not understand.
/// Unknown blocks keep their JSON and place; unknown properties on the root, notes, blocks and
/// links survive edits, normalization, undo and saves; the file format version decides read
/// or read-only; the first upgrade keeps one exact copy of the old file; assets that preserved
/// data may still use are never deleted.
/// </summary>
public sealed class NotesTolerantPersistenceTests : IDisposable
{
    private const string NoteId = "6f1c2c8e-8c39-4d43-9a3e-1b1c2d3e4f50";
    private const string TextAId = "1a2b3c4d-0000-4000-8000-000000000001";
    private const string UnknownId = "1a2b3c4d-0000-4000-8000-000000000002";
    private const string TextBId = "1a2b3c4d-0000-4000-8000-000000000003";

    // Every JSON kind, nesting, nulls, a number beyond long, Unicode and escapes.
    private const string UnknownBlock = """
        {
          "$type": "documentV9",
          "id": "1a2b3c4d-0000-4000-8000-000000000002",
          "assetFileName": "0123456789abcdef0123456789abcdef.pdf",
          "title": null,
          "pages": 12,
          "ratio": 1.5,
          "big": 12345678901234567890,
          "flags": [true, false, null],
          "nested": { "a": [1, { "b": "c" }], "emptyObject": {}, "emptyArray": [] },
          "unicode": "שלום 🌍 \u0007 \"quoted\""
        }
        """;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "FloatingTools.Tests", "n1-" + Guid.NewGuid().ToString("N"));

    private string NotesPath => Path.Combine(_directory, "notes.json");
    // The once-per-upgrade copy made when a file is raised to the current format.
    private string BackupPath => Path.Combine(_directory, $"notes.before-format-{NotesFormat.Current}.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static string Text(string id, string text, string extra = "") =>
        $$"""{ "$type": "text", "id": "{{id}}", "text": "{{text}}"{{extra}} }""";

    private static string Notes(string blocks, string noteExtra = "", string rootExtra = "") => $$"""
        {
          {{rootExtra}}
          "notes": [
            {
              "id": "{{NoteId}}",
              "title": "Kept",
              "hasManualTitle": true,
              {{noteExtra}}
              "blocks": [ {{blocks}} ],
              "createdAt": "2026-10-01T10:00:00+00:00",
              "updatedAt": "2026-10-01T10:00:00+00:00"
            }
          ],
          "lastOpenedNoteId": "{{NoteId}}"
        }
        """;

    private static string TextUnknownText(string noteExtra = "", string rootExtra = "") =>
        Notes($"{Text(TextAId, "Before")}, {UnknownBlock}, {Text(TextBId, "After")}", noteExtra, rootExtra);

    private async Task<string> WriteAsync(string json)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(NotesPath, json);
        return NotesPath;
    }

    private async Task<NotesToolViewModel> OpenAsync(string json, INotesImageStore? images = null)
    {
        await WriteAsync(json);
        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1), imageStore: images);
        await vm.InitializeAsync();
        return vm;
    }

    private JsonNode Saved() => JsonNode.Parse(File.ReadAllText(NotesPath))!;

    private static JsonArray SavedBlocks(JsonNode root) => root["notes"]![0]!["blocks"]!.AsArray();

    private static JsonNode Block(JsonNode root, string id) =>
        SavedBlocks(root).Single(block => (string?)block!["id"] == id)!;

    private static void AssertUnknownIntact(JsonNode root)
    {
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(UnknownBlock), Block(root, UnknownId)),
            "the unknown block's JSON survived semantically unchanged");
        Assert.Equal(new[] { TextAId, UnknownId, TextBId },
            SavedBlocks(root).Select(block => (string?)block!["id"]).ToArray());
    }

    // ------------------------------------------------------------------ legacy

    [Fact]
    public async Task ALegacyFileWithoutAVersion_LoadsNormally_AndSavesAsTheCurrentFormat()
    {
        var legacy = Notes($"{Text(TextAId, "Before")}, {Text(TextBId, "After")}");
        await WriteAsync(legacy);
        var store = new JsonNotesStore(NotesPath);

        var state = await store.LoadAsync();

        Assert.False(state.IsReadOnlyFutureFormat);
        Assert.Equal("BeforeAfter", ((TextNoteBlock)Assert.Single(Assert.Single(state.Notes).Blocks)).Text);
        await store.SaveAsync(state);
        Assert.Equal(NotesFormat.Current.ToString(), (string?)Saved()[NotesFormat.PropertyName]);
        Assert.Equal("BeforeAfter", (string?)SavedBlocks(Saved())[0]!["text"]);
    }

    [Fact]
    public async Task EveryCurrentBlockKindAndF2Data_RoundTripsUnchanged()
    {
        var note = new NoteDocument
        {
            Id = Guid.Parse(NoteId), Title = "All kinds", HasManualTitle = true,
            CreatedAt = DateTimeOffset.Parse("2026-10-01T10:00:00+00:00"), UpdatedAt = DateTimeOffset.Parse("2026-10-02T10:00:00+00:00"),
            Blocks =
            [
                new TextNoteBlock { Text = "ראו $\\binom{4}{2}$ כאן", MathInputs = [new(@"\binom{4}{2}", "4בחירה2")] },
                new ImageNoteBlock { AssetFileName = "a.png", NaturalWidth = 640, NaturalHeight = 320, DisplayWidth = 300, Title = "Pic", IsCollapsed = true },
                new TextNoteBlock { Text = "a \\$5 and \\\\$x$", MathEscapes = true, PreserveBoundaryBefore = true },
                new LinkListNoteBlock { Items = [new NoteLinkItem { Url = "https://example.com", DisplayName = "Example" }] },
                new FormulaNoteBlock { Source = @"\frac{1}{2}", Syntax = "latex" },
            ]
        };
        Directory.CreateDirectory(_directory);
        var store = new JsonNotesStore(NotesPath);
        await store.SaveAsync(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id });
        var first = Saved();

        var reloaded = await new JsonNotesStore(NotesPath).LoadAsync();
        await new JsonNotesStore(NotesPath).SaveAsync(reloaded);

        Assert.True(JsonNode.DeepEquals(first, Saved()));
        var blocks = Assert.Single(reloaded.Notes).Blocks;
        Assert.Equal([new InlineMathInput(@"\binom{4}{2}", "4בחירה2")], ((TextNoteBlock)blocks[0]).MathInputs);
        Assert.True(((TextNoteBlock)blocks[2]).MathEscapes);
        Assert.Equal("Example", ((LinkListNoteBlock)blocks[3]).Items.Single().DisplayName);
        // A computed property is written but never read back as an unknown one.
        var link = SavedBlocks(Saved())[3]!["items"]![0]!.AsObject();
        Assert.Single(link, property => property.Key.Equals("visibleName", StringComparison.OrdinalIgnoreCase));
        Assert.Null(((LinkListNoteBlock)blocks[3]).Items.Single().ExtensionData);
    }

    // ------------------------------------------------------------------ unknown blocks

    [Fact]
    public async Task AnUnknownBlock_LoadsInPlace_AndItsJsonSurvivesSaveAndReload()
    {
        await WriteAsync(TextUnknownText());
        var store = new JsonNotesStore(NotesPath);

        var state = await store.LoadAsync();

        var blocks = Assert.Single(state.Notes).Blocks;
        Assert.Equal(3, blocks.Count); // never merged across, never dropped
        var unknown = Assert.IsType<UnknownNoteBlock>(blocks[1]);
        Assert.Equal("documentV9", unknown.TypeName);
        Assert.Equal(Guid.Parse(UnknownId), unknown.Id);
        Assert.Equal("Before", ((TextNoteBlock)blocks[0]).Text);
        Assert.Equal("After", ((TextNoteBlock)blocks[2]).Text);

        await store.SaveAsync(state);
        AssertUnknownIntact(Saved());
        var again = await new JsonNotesStore(NotesPath).LoadAsync();
        await new JsonNotesStore(NotesPath).SaveAsync(again);
        AssertUnknownIntact(Saved());
    }

    [Theory]
    [InlineData("{ \"id\": \"1a2b3c4d-0000-4000-8000-000000000002\", \"payload\": 1 }")]  // no $type at all
    [InlineData("{ \"payload\": 1, \"$type\": \"laterFirst\" }")]                          // $type not first, no id
    public async Task UnknownShapes_AreKeptToo(string block)
    {
        await WriteAsync(Notes($"{Text(TextAId, "Before")}, {block}"));
        var store = new JsonNotesStore(NotesPath);
        var state = await store.LoadAsync();
        Assert.IsType<UnknownNoteBlock>(Assert.Single(state.Notes).Blocks[1]);
        await store.SaveAsync(state);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(block), SavedBlocks(Saved())[1]));
    }

    [Fact]
    public async Task EditingAnotherBlock_KeepsTheUnknownBlock()
    {
        var vm = await OpenAsync(TextUnknownText());
        Assert.False(vm.IsReadOnly);
        Assert.IsType<UnknownNoteBlock>(vm.ActiveBlocks[1]);

        ((TextNoteBlock)vm.ActiveBlocks[0]).Text = "Before, edited";
        await vm.SaveNowAsync();

        Assert.Equal("Before, edited", (string?)Block(Saved(), TextAId)["text"]);
        AssertUnknownIntact(Saved());
    }

    [Fact]
    public async Task RenamingTheNote_KeepsTheUnknownBlock()
    {
        var vm = await OpenAsync(TextUnknownText());
        vm.BeginRenameCommand.Execute(vm.ActiveNote);
        vm.RenameText = "Renamed";
        await vm.SaveRenameCommand.ExecuteAsync(null);

        Assert.Equal("Renamed", (string?)Saved()["notes"]![0]!["title"]);
        AssertUnknownIntact(Saved());
    }

    [Fact]
    public async Task Normalization_NeverJoinsAcrossOrMovesAnUnknownBlock()
    {
        var vm = await OpenAsync(TextUnknownText());
        await vm.NormalizeActiveTextBlocksAsync();
        var editor = new ActiveNoteEditor(TimeSpan.FromHours(1));
        editor.NormalizeTextBlocks(vm.ActiveNote!);
        NotesMigrationPipeline.Apply(new NotesStorageState { Notes = [vm.ActiveNote!] });

        Assert.Equal(3, vm.ActiveBlocks.Count);
        Assert.IsType<UnknownNoteBlock>(vm.ActiveBlocks[1]);
        await vm.SaveNowAsync();
        AssertUnknownIntact(Saved());
    }

    [Fact]
    public async Task UndoAndRedo_KeepTheUnknownBlockAndItsJson()
    {
        var vm = await OpenAsync(TextUnknownText());
        Assert.NotNull(await vm.InsertTextBlockBeforeAsync(vm.ActiveBlocks[0])); // a document step (snapshot)
        Assert.Equal(4, vm.ActiveBlocks.Count);

        await vm.UndoDocumentOperationAsync();
        Assert.Equal(3, vm.ActiveBlocks.Count);
        await vm.RedoDocumentOperationAsync();
        await vm.UndoDocumentOperationAsync();

        Assert.IsType<UnknownNoteBlock>(vm.ActiveBlocks[1]);
        await vm.SaveNowAsync();
        AssertUnknownIntact(Saved());
    }

    [Fact]
    public async Task TheMigrationPipeline_RunsOnKnownDataAndLeavesUnknownDataAlone()
    {
        var legacyLink = """{ "$type": "link", "id": "1a2b3c4d-0000-4000-8000-0000000000aa", "url": "https://a.example", "displayName": "A" }""";
        await WriteAsync(Notes($"{legacyLink}, {UnknownBlock}", noteExtra: "\"isTitleLocked\": true,"));
        var store = new JsonNotesStore(NotesPath);

        var state = await store.LoadAsync();

        var blocks = Assert.Single(state.Notes).Blocks;
        Assert.Equal("A", Assert.IsType<TextNoteBlock>(blocks[0]).Text); // the legacy link became text
        Assert.IsType<UnknownNoteBlock>(blocks[1]);
        Assert.True(state.Notes[0].HasManualTitle);
        await store.SaveAsync(state);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(UnknownBlock), SavedBlocks(Saved())[1]));
    }

    [Fact]
    public async Task ANoteHoldingOnlyAnUnknownBlock_IsNeverDroppedAsEmpty()
    {
        var json = Notes(UnknownBlock).Replace("\"hasManualTitle\": true,", string.Empty);
        var vm = await OpenAsync(json);

        Assert.Single(vm.Notes);
        await vm.SaveNowAsync();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(UnknownBlock), SavedBlocks(Saved())[0]));
    }

    [Fact]
    public async Task ExportsAndSearch_HandleUnknownBlocks()
    {
        var vm = await OpenAsync(TextUnknownText());
        var note = vm.ActiveNote!;

        var markdown = System.Text.Encoding.UTF8.GetString(NoteMarkdownExporter.Create(note, "kept").Content);
        Assert.Contains(NotesCompatibility.ExportPlaceholder, markdown);
        Assert.Contains("Before", markdown);
        Assert.DoesNotContain("documentV9", markdown);
        Assert.NotEmpty(NoteWordExporter.Create(note).Content);
        NoteExportResult? pdf = null;
        WpfTestApplication.Run(() => pdf = NotePdfExporter.Create(note)); // renders text with WPF
        Assert.NotEmpty(pdf!.Content);

        vm.SearchQuery = "emptyObject"; // only inside the unknown block's JSON
        Assert.Empty(vm.FilteredNotes);
        vm.SearchQuery = "After";
        Assert.Single(vm.FilteredNotes);
    }

    // ------------------------------------------------------------------ unknown properties

    [Fact]
    public async Task UnknownPropertiesOnRootNoteAndEveryKnownBlock_SurviveEditsAndSaves()
    {
        const string future = "\"futureSetting\": { \"mode\": \"masonry\", \"levels\": [1, 2, null] },";
        var blocks = string.Join(", ",
            Text(TextAId, "Before", ", \"futureMarks\": [{ \"s\": 0, \"l\": 3, \"b\": true }]"),
            """{ "$type": "image", "id": "1a2b3c4d-0000-4000-8000-0000000000b1", "assetFileName": "pic.png", "naturalWidth": 10, "naturalHeight": 10, "displayWidth": 10, "futureLayoutMode": "masonry" }""",
            """{ "$type": "linkList", "id": "1a2b3c4d-0000-4000-8000-0000000000b2", "items": [ { "id": "1a2b3c4d-0000-4000-8000-0000000000b3", "url": "https://x.example", "displayName": "X", "futureIcon": "star" } ], "futureView": "chips" }""",
            """{ "$type": "formula", "id": "1a2b3c4d-0000-4000-8000-0000000000b4", "source": "x^2", "syntax": "latex", "futureResult": { "value": 4 } }""");
        var vm = await OpenAsync(Notes(blocks, noteExtra: "\"futurePinned\": true,", rootExtra: future));

        // Edit known fields of the same objects.
        var image = vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();
        await vm.RenameImageAsync(image, "Renamed picture");
        ((TextNoteBlock)vm.ActiveBlocks[0]).Text = "Before, edited";
        await vm.SaveNowAsync();

        var root = Saved();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{ \"mode\": \"masonry\", \"levels\": [1, 2, null] }"), root["futureSetting"]));
        Assert.Equal(true, (bool?)root["notes"]![0]!["futurePinned"]);
        Assert.Equal("Before, edited", (string?)Block(root, TextAId)["text"]);
        Assert.Equal(3, (int?)Block(root, TextAId)["futureMarks"]![0]!["l"]);
        Assert.Equal("Renamed picture", (string?)Block(root, "1a2b3c4d-0000-4000-8000-0000000000b1")["title"]);
        Assert.Equal("masonry", (string?)Block(root, "1a2b3c4d-0000-4000-8000-0000000000b1")["futureLayoutMode"]);
        Assert.Equal("chips", (string?)Block(root, "1a2b3c4d-0000-4000-8000-0000000000b2")["futureView"]);
        Assert.Equal("star", (string?)Block(root, "1a2b3c4d-0000-4000-8000-0000000000b2")["items"]![0]!["futureIcon"]);
        Assert.Equal(4, (int?)Block(root, "1a2b3c4d-0000-4000-8000-0000000000b4")["futureResult"]!["value"]);
    }

    [Fact]
    public async Task UnknownProperties_SurviveUndoRedoAndCloning()
    {
        var vm = await OpenAsync(Notes(string.Join(", ",
            Text(TextAId, "Before", ", \"futureMarks\": [1]"),
            """{ "$type": "image", "id": "1a2b3c4d-0000-4000-8000-0000000000b1", "assetFileName": "pic.png", "naturalWidth": 10, "naturalHeight": 10, "displayWidth": 10, "futureLayoutMode": "masonry" }""")));
        var image = vm.ActiveBlocks.OfType<ImageNoteBlock>().Single();

        await vm.RenameImageAsync(image, "Step"); // a snapshot of every block
        await vm.UndoDocumentOperationAsync();
        await vm.RedoDocumentOperationAsync();
        await vm.UndoDocumentOperationAsync();

        var clone = (ImageNoteBlock)new ActiveNoteEditor(TimeSpan.FromHours(1)).CloneBlock(vm.ActiveBlocks.OfType<ImageNoteBlock>().Single());
        Assert.Equal("\"masonry\"", clone.ExtensionData!["futureLayoutMode"].GetRawText());
        await vm.SaveNowAsync();
        Assert.Equal("masonry", (string?)Block(Saved(), "1a2b3c4d-0000-4000-8000-0000000000b1")["futureLayoutMode"]);
        Assert.Equal(1, (int?)Block(Saved(), TextAId)["futureMarks"]![0]);
    }

    [Fact]
    public async Task TextBlocksCarryingUnknownProperties_AreNeverJoined()
    {
        // Two adjacent text blocks (as an older build's deletion between them would leave):
        // joining would shift a newer build's text-relative data, so they stay apart.
        var json = Notes(string.Join(", ",
            Text(TextAId, "One", ", \"futureMarks\": [{ \"s\": 0, \"l\": 3 }]"),
            Text(TextBId, "Two")));
        await WriteAsync(json);
        var state = await new JsonNotesStore(NotesPath).LoadAsync();

        Assert.Equal(2, Assert.Single(state.Notes).Blocks.Count);
        new ActiveNoteEditor(TimeSpan.FromHours(1)).NormalizeTextBlocks(state.Notes[0]);
        Assert.Equal(2, state.Notes[0].Blocks.Count);
    }

    // ------------------------------------------------------------------ format version

    [Theory]
    [InlineData(null)]
    [InlineData("\"1.0\"")]
    [InlineData("\"1.1\"")]
    [InlineData("1")]
    public async Task SupportedVersions_ReadAndWriteNormally(string? version)
    {
        var root = version is null ? "" : $"\"formatVersion\": {version},";
        var vm = await OpenAsync(TextUnknownText(rootExtra: root));

        Assert.False(vm.IsReadOnly);
        Assert.True(vm.CanEdit);
        ((TextNoteBlock)vm.ActiveBlocks[0]).Text = "Edited";
        await vm.SaveNowAsync();
        Assert.Equal(NotesFormat.Current.ToString(), (string?)Saved()[NotesFormat.PropertyName]);
        Assert.Equal("Edited", (string?)Block(Saved(), TextAId)["text"]);
    }

    [Fact]
    public async Task AnOlderSupportedVersion_IsMigratedAndUpgraded()
    {
        var legacyLink = """{ "$type": "link", "id": "1a2b3c4d-0000-4000-8000-0000000000aa", "url": "https://a.example", "displayName": "A" }""";
        var vm = await OpenAsync(Notes(legacyLink, rootExtra: "\"formatVersion\": \"1.0\","));

        Assert.Equal("A", vm.ActiveBlocks.OfType<TextNoteBlock>().Single().Text);
        Assert.Equal(NotesFormat.Current.ToString(), (string?)Saved()[NotesFormat.PropertyName]); // initialize saved it
        Assert.True(File.Exists(BackupPath));
    }

    [Fact]
    public async Task ANewerMinorVersion_IsReadAndWrittenNormally_AndKeepsItsVersion()
    {
        var vm = await OpenAsync(TextUnknownText(rootExtra: "\"formatVersion\": \"1.7\","));

        Assert.False(vm.IsReadOnly);
        ((TextNoteBlock)vm.ActiveBlocks[0]).Text = "Edited";
        await vm.SaveNowAsync();
        Assert.Equal("1.7", (string?)Saved()[NotesFormat.PropertyName]);
        Assert.False(File.Exists(Path.Combine(_directory, "notes.before-format-1.7.json")));
        AssertUnknownIntact(Saved());
    }

    [Theory]
    [InlineData("\"2.0\"")]
    [InlineData("2")]
    [InlineData("\"banana\"")]   // a version this build cannot read is never overwritten either
    [InlineData("{ \"major\": 2 }")]
    public async Task ANewerMajorVersion_OpensReadOnly_AndNothingIsEverWritten(string version)
    {
        var json = TextUnknownText(rootExtra: $"\"formatVersion\": {version},");
        var vm = await OpenAsync(json);
        var original = await File.ReadAllBytesAsync(NotesPath);

        Assert.True(vm.IsReadOnly);
        Assert.False(vm.CanEdit);
        Assert.False(vm.HasLoadFailure); // not corrupt
        Assert.Equal("Before", ((TextNoteBlock)vm.ActiveBlocks[0]).Text); // readable

        // Autosave, explicit saves and every kind of change are refused; the file never moves.
        await vm.NewNoteCommand.ExecuteAsync(null);
        await vm.NewTemporaryNoteCommand.ExecuteAsync(null);
        await vm.DeleteNoteCommand.ExecuteAsync(vm.ActiveNote);
        vm.BeginRenameCommand.Execute(vm.ActiveNote);
        Assert.Null(vm.RenamingNote);
        Assert.Null(await vm.InsertTextBlockBeforeAsync(vm.ActiveBlocks[0]));
        await vm.UndoDocumentOperationAsync();
        await vm.NormalizeActiveTextBlocksAsync();
        await vm.SaveNowAsync();
        await vm.LeaveAsync();
        await vm.PrepareForExitAsync();

        Assert.Single(vm.Notes);
        Assert.Equal(3, vm.ActiveBlocks.Count);
        Assert.Equal(original, await File.ReadAllBytesAsync(NotesPath));
        Assert.False(File.Exists(BackupPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.unreadable-*"));
    }

    [Fact]
    public async Task ANewerMajorVersion_IsRefusedByTheStoreItself()
    {
        await WriteAsync(TextUnknownText(rootExtra: "\"formatVersion\": \"3.2\","));
        var original = await File.ReadAllBytesAsync(NotesPath);
        var store = new JsonNotesStore(NotesPath);

        var state = await store.LoadAsync();

        Assert.True(state.IsReadOnlyFutureFormat);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(state));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(new NotesStorageState()));
        Assert.Equal(original, await File.ReadAllBytesAsync(NotesPath));
    }

    [Fact]
    public async Task ANewerMajorVersionThisBuildCannotParse_StillOpensReadOnlyAndEmpty()
    {
        await WriteAsync("""{ "formatVersion": "2.0", "notes": { "someday": "a different shape" } }""");
        var original = await File.ReadAllBytesAsync(NotesPath);
        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));

        await vm.InitializeAsync();
        await vm.SaveNowAsync();

        Assert.True(vm.IsReadOnly);
        Assert.False(vm.HasLoadFailure);
        Assert.Equal(original, await File.ReadAllBytesAsync(NotesPath));
    }

    // ------------------------------------------------------------------ backup

    [Fact]
    public async Task TheFirstUpgradeSave_KeepsOneExactCopyOfTheOldFile_NeverReplacedLater()
    {
        var legacy = TextUnknownText();
        await WriteAsync(legacy);
        var oldBytes = await File.ReadAllBytesAsync(NotesPath);
        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));

        await vm.InitializeAsync(); // its first save upgrades the file

        Assert.True(File.Exists(BackupPath));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(BackupPath));
        Assert.NotEqual(oldBytes, await File.ReadAllBytesAsync(NotesPath));

        ((TextNoteBlock)vm.ActiveBlocks[0]).Text = "Second save";
        await vm.SaveNowAsync();
        var reopened = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));
        await reopened.InitializeAsync();
        await reopened.SaveNowAsync();

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(BackupPath));
        Assert.Single(Directory.GetFiles(_directory, "notes.before-format-*"));
    }

    [Fact]
    public async Task ANewInstallation_OrABlankFile_MakesNoBackup()
    {
        Directory.CreateDirectory(_directory);
        var fresh = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));
        await fresh.InitializeAsync();
        ((TextNoteBlock)fresh.ActiveBlocks[0]).Text = "First note";
        await fresh.SaveNowAsync();
        Assert.True(File.Exists(NotesPath));
        Assert.False(File.Exists(BackupPath));

        await File.WriteAllTextAsync(NotesPath, "   ");
        var blank = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));
        await blank.InitializeAsync();
        ((TextNoteBlock)blank.ActiveBlocks[0]).Text = "Again";
        await blank.SaveNowAsync();
        Assert.False(File.Exists(BackupPath));
    }

    [Fact]
    public async Task ABackupThatCannotBeMade_LeavesTheNotesFileUntouched_AndIsRetried()
    {
        await WriteAsync(TextUnknownText());
        var oldBytes = await File.ReadAllBytesAsync(NotesPath);
        Directory.CreateDirectory(BackupPath); // a directory where the copy must go: the copy fails
        var store = new JsonNotesStore(NotesPath);
        var state = await store.LoadAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => store.SaveAsync(state));

        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(NotesPath));
        Assert.False(File.Exists(NotesPath + ".tmp"));

        Directory.Delete(BackupPath);
        await store.SaveAsync(state);
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(BackupPath));
        AssertUnknownIntact(Saved());
    }

    // ------------------------------------------------------------------ corruption

    [Fact]
    public async Task AMalformedFile_IsStillUnreadable_NotReadOnlyAndNotUpgraded()
    {
        await WriteAsync("{ \"notes\": [ broken");
        var original = await File.ReadAllBytesAsync(NotesPath);
        var vm = new NotesToolViewModel(new JsonNotesStore(NotesPath), TimeSpan.FromHours(1));

        await vm.InitializeAsync();
        await vm.SaveNowAsync();

        Assert.True(vm.HasLoadFailure);
        Assert.False(vm.IsReadOnly);
        Assert.Equal(original, await File.ReadAllBytesAsync(NotesPath));
        Assert.False(File.Exists(BackupPath));
        Assert.Single(Directory.GetFiles(_directory, "notes.unreadable-*"));
    }

    // ------------------------------------------------------------------ assets

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssetCleanup_KeepsAnyAssetThatPreservedDataMentions(bool mentioned)
    {
        const string asset = "fedcba9876543210fedcba9876543210.png";
        var unknown = mentioned
            ? """{ "$type": "gallery", "id": "1a2b3c4d-0000-4000-8000-0000000000c1", "images": [ { "file": "fedcba9876543210fedcba9876543210" } ] }"""
            : """{ "$type": "gallery", "id": "1a2b3c4d-0000-4000-8000-0000000000c1", "images": [] }""";
        var otherNote = "6f1c2c8e-8c39-4d43-9a3e-1b1c2d3e4f51";
        var json = $$"""
            {
              "notes": [
                { "id": "{{NoteId}}", "title": "With image", "hasManualTitle": true, "blocks": [
                  { "$type": "image", "id": "1a2b3c4d-0000-4000-8000-0000000000c2", "assetFileName": "{{asset}}", "naturalWidth": 10, "naturalHeight": 10, "displayWidth": 10 } ],
                  "createdAt": "2026-10-01T10:00:00+00:00", "updatedAt": "2026-10-02T10:00:00+00:00" },
                { "id": "{{otherNote}}", "title": "From a newer build", "hasManualTitle": true, "blocks": [ {{unknown}} ],
                  "createdAt": "2026-10-01T10:00:00+00:00", "updatedAt": "2026-10-01T10:00:00+00:00" }
              ]
            }
            """;
        var images = new RecordingImageStore();
        var vm = await OpenAsync(json, images);

        await vm.DeleteNoteCommand.ExecuteAsync(vm.Notes.Single(note => note.Id == Guid.Parse(NoteId)));

        if (mentioned) Assert.Empty(images.Deleted);   // a newer build may still use it
        else Assert.Equal([asset], images.Deleted);     // nothing else refers to it
    }

    private sealed class RecordingImageStore : INotesImageStore
    {
        public List<string> Deleted { get; } = [];

        public Task<ManagedNoteImage> ImportPngAsync(byte[] pngBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ManagedNoteImage> ImportFileAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public string GetAbsolutePath(string assetFileName) => Path.Combine(Path.GetTempPath(), "missing-" + assetFileName);

        public Task DeleteAsync(string assetFileName, CancellationToken cancellationToken = default)
        {
            Deleted.Add(assetFileName);
            return Task.CompletedTask;
        }
    }
}
