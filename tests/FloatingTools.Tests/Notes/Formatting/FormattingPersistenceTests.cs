using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes.Formatting;

/// <summary>N5: formatting in notes.json — additive, tolerant, fingerprinted, versioned.</summary>
public sealed class FormattingPersistenceTests : IDisposable
{
    private const string NoteId = "5a000000-0000-4000-8000-000000000001";
    private const string BlockId = "5a000000-0000-4000-8000-0000000000b1";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"notes-n5-{Guid.NewGuid():N}");

    public FormattingPersistenceTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private string NotesPath => Path.Combine(_directory, "notes.json");

    private static string File(string blockJson, string version = "\"1.2\"") => $$"""
        {
          "formatVersion": {{version}},
          "notes": [ {
            "id": "{{NoteId}}", "title": "Formatted", "hasManualTitle": true,
            "createdAt": "2026-10-14T10:00:00+00:00", "updatedAt": "2026-10-14T10:00:00+00:00",
            "blocks": [ {{blockJson}} ]
          } ],
          "lastOpenedNoteId": "{{NoteId}}"
        }
        """;

    private static string TextBlock(string text, string? formattingJson = null, string extra = "") =>
        $$"""{ "$type": "text", "id": "{{BlockId}}", "text": {{JsonSerializer.Serialize(text)}}{{(formattingJson is null ? "" : $", \"formatting\": {formattingJson}")}}{{extra}} }""";

    private static string Hash(string text) => TextFingerprint.Of(text, escapes: false);

    private async Task<TextNoteBlock> LoadAsync(string json)
    {
        await System.IO.File.WriteAllTextAsync(NotesPath, json);
        var state = await new JsonNotesStore(NotesPath).LoadAsync();
        return (TextNoteBlock)Assert.Single(Assert.Single(state.Notes).Blocks);
    }

    private async Task<JsonNode> RoundTripAsync(string json)
    {
        await System.IO.File.WriteAllTextAsync(NotesPath, json);
        var store = new JsonNotesStore(NotesPath);
        await store.SaveAsync(await store.LoadAsync());
        return JsonNode.Parse(await System.IO.File.ReadAllTextAsync(NotesPath))!;
    }

    private static JsonNode SavedBlock(JsonNode root) => root["notes"]![0]!["blocks"]![0]!;

    // ------------------------------------------------------------------ old and new blocks

    [Fact]
    public async Task AnOldBlockWithoutFormatting_LoadsAndSavesWithoutAFormattingProperty()
    {
        var root = await RoundTripAsync(File(TextBlock("Plain text"), version: "\"1.1\""));

        Assert.Null(SavedBlock(root)["formatting"]);
        Assert.Equal("Plain text", (string?)SavedBlock(root)["text"]);
        Assert.Equal(NotesFormat.Current.ToString(), (string?)root[NotesFormat.PropertyName]);
    }

    [Fact]
    public async Task FormattedText_RoundTripsWithEveryKindItsParagraphsAndUnknownData()
    {
        const string text = "Hello brave\nnew world";
        var formatting = $$"""
            {
              "version": 1, "textHash": "{{Hash(text)}}",
              "marks": [
                { "kind": "bold", "start": 0, "length": 5 },
                { "kind": "italic", "start": 3, "length": 5 },
                { "kind": "link", "start": 6, "length": 5, "url": "https://example.com/" },
                { "kind": "fontSize", "start": 12, "length": 3, "points": 14 },
                { "kind": "fontFamily", "start": 16, "length": 5, "family": "Georgia", "weight": "light" },
                { "kind": "underline", "start": 0, "length": 2, "style": "wavy" }
              ],
              "paragraphs": [ { "index": 1, "align": "center", "indent": 2 } ],
              "theme": { "name": "future" }
            }
            """;

        var block = await LoadAsync(File(TextBlock(text, formatting)));
        var resolved = TextBlockFormatting.Resolve(block);
        Assert.Equal(new CharacterStyle(Bold: true, Italic: true, null, null, null), resolved.StyleAt(4));
        Assert.Equal("https://example.com/", resolved.StyleAt(7).Link);
        Assert.Equal(14, resolved.StyleAt(13).Points);
        Assert.Equal("Georgia", resolved.StyleAt(17).Family);
        Assert.Equal(NoteParagraphAlignment.Center, resolved.AlignmentOf(1));

        var saved = SavedBlock(await RoundTripAsync(File(TextBlock(text, formatting))))["formatting"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(formatting), saved), saved.ToJsonString());
    }

    // ------------------------------------------------------------------ stale formatting

    [Fact]
    public async Task FormattingKeptByABuildThatEditedTheText_IsNeverAppliedToTheNewText()
    {
        // An N1-era build kept "formatting" as an unknown property while the user edited the text.
        var formatting = $$"""{ "version": 1, "textHash": "{{Hash("Hello")}}", "marks": [ { "kind": "bold", "start": 0, "length": 5 } ] }""";

        var block = await LoadAsync(File(TextBlock("Goodbye, Hello", formatting)));

        Assert.Equal("Goodbye, Hello", block.Text);
        Assert.Null(block.Formatting);
        Assert.True(TextBlockFormatting.Resolve(block).IsEmpty);
        Assert.Null(SavedBlock(await RoundTripAsync(File(TextBlock("Goodbye, Hello", formatting))))["formatting"]);
    }

    [Fact]
    public void ABlockDropsFormattingWrittenForOtherText_AsSoonAsItsTextChanges()
    {
        var block = new TextNoteBlock { Text = "Hello" };
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create([NoteTextMark.Bold(0, 5)], [], TextUnits.FromProse("Hello")), "Hello", false);
        Assert.NotNull(block.Formatting);

        block.Text = "Hello there"; // the legacy TextBox editor, for example
        Assert.Null(block.Formatting);
    }

    [Fact]
    public void WritersSetFormattingFirst_ThenTheTextItDescribes()
    {
        var block = new TextNoteBlock { Text = "old" };
        block.Formatting = NoteTextFormatting.From(TextFormatting.Create([NoteTextMark.Italic(0, 3)], [], TextUnits.FromProse("new")), "new", false);
        block.Text = "new";
        Assert.NotNull(block.Formatting);
        Assert.True(TextBlockFormatting.Resolve(block).StyleAt(1).Italic);
    }

    // ------------------------------------------------------------------ tolerance

    [Theory]
    [InlineData("\"not an object\"")]
    [InlineData("[1, 2, 3]")]
    [InlineData("""{ "version": "two", "marks": [] }""")]
    [InlineData("""{ "version": 1, "marks": { "kind": "bold" } }""")]
    [InlineData("""{ "version": 1, "marks": [ 7, null, { "kind": 5, "start": 0, "length": 1 }, { "kind": "bold", "start": -1, "length": 2 }, { "kind": "bold", "start": "0", "length": 2 } ] }""")]
    [InlineData("""{ "version": 1, "textHash": 12, "marks": [ { "kind": "fontSize", "start": 0, "length": 2, "points": "huge" } ] }""")]
    public async Task MalformedFormatting_NeverMakesTheNotesUnreadable(string formatting)
    {
        var block = await LoadAsync(File(TextBlock("Text survives", formatting)));

        Assert.Equal("Text survives", block.Text);
        Assert.True(TextBlockFormatting.Resolve(block).IsEmpty);
    }

    [Fact]
    public async Task UnusableValuesOfKnownKinds_AreKeptAsTheyWere()
    {
        const string text = "abcdef";
        var formatting = $$"""{ "version": 1, "textHash": "{{Hash(text)}}", "marks": [ { "kind": "fontSize", "start": 0, "length": 2, "points": "huge" }, { "kind": "link", "start": 2, "length": 2, "url": "mailto:a@b.c" } ] }""";

        var block = await LoadAsync(File(TextBlock(text, formatting)));
        Assert.All(TextBlockFormatting.Resolve(block).Marks, mark => Assert.Equal(NoteMarkKind.Unknown, mark.Type));
        var saved = SavedBlock(await RoundTripAsync(File(TextBlock(text, formatting))))["formatting"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(formatting), saved), saved.ToJsonString());
    }

    [Fact]
    public async Task ANewerFormattingVersion_IsKeptWhole_NeverShown_AndNeverJoined()
    {
        var formatting = """{ "version": 2, "spans": [ { "from": 0, "to": 4, "style": "heading" } ] }""";

        var block = await LoadAsync(File(TextBlock("Body", formatting)));
        Assert.True(block.Formatting!.IsOpaque);
        Assert.True(TextBlockFormatting.Resolve(block).IsEmpty);
        Assert.False(NotesCompatibility.CanJoin(block, new TextNoteBlock { Text = "more" }));
        Assert.False(NotesCompatibility.CanJoin(new TextNoteBlock { Text = "before" }, block));

        block.Text = "Body edited"; // kept: its own build decides whether it still applies
        Assert.True(block.Formatting!.IsOpaque);

        var saved = SavedBlock(await RoundTripAsync(File(TextBlock("Body", formatting))))["formatting"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(formatting), saved));
    }

    [Fact]
    public async Task N1PreservedProperties_StillSurviveBesideFormatting()
    {
        const string text = "Kept";
        var formatting = $$"""{ "version": 1, "textHash": "{{Hash(text)}}", "marks": [ { "kind": "bold", "start": 0, "length": 4 } ] }""";

        var block = SavedBlock(await RoundTripAsync(File(TextBlock(text, formatting, extra: """, "futureFlag": { "a": [1, 2] }"""))));

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "a": [1, 2] }"""), block["futureFlag"]));
        Assert.Equal("bold", (string?)block["formatting"]!["marks"]![0]!["kind"]);
    }

    // ------------------------------------------------------------------ format version

    [Fact]
    public void TheCurrentFormat_Is1Point2()
    {
        Assert.Equal(new NotesFormat(1, 2), NotesFormat.Current);
        Assert.True(new NotesFormat(1, 1) < NotesFormat.Current);
    }

    [Fact]
    public async Task A1Point1File_IsUpgradedOnce_WithItsOwnBackup_AndOlderBackupsStay()
    {
        var olderBackup = Path.Combine(_directory, "notes.before-format-1.1.json");
        await System.IO.File.WriteAllTextAsync(olderBackup, "the 1.0 file, kept since N1");
        var original = File(TextBlock("Upgrade me"), version: "\"1.1\"");
        await System.IO.File.WriteAllTextAsync(NotesPath, original);

        var store = new JsonNotesStore(NotesPath);
        await store.SaveAsync(await store.LoadAsync());
        await store.SaveAsync(await store.LoadAsync());

        var backup = Path.Combine(_directory, "notes.before-format-1.2.json");
        Assert.Equal(original, await System.IO.File.ReadAllTextAsync(backup));
        Assert.Equal("the 1.0 file, kept since N1", await System.IO.File.ReadAllTextAsync(olderBackup));
        Assert.Equal("1.2", (string?)JsonNode.Parse(await System.IO.File.ReadAllTextAsync(NotesPath))![NotesFormat.PropertyName]);
        Assert.Equal(2, Directory.GetFiles(_directory, "notes.before-format-*").Length);
    }

    [Fact]
    public async Task ANewerMinorFile_KeepsItsVersion_AndItsFormatting()
    {
        const string text = "Minor";
        var formatting = $$"""{ "version": 1, "textHash": "{{Hash(text)}}", "marks": [ { "kind": "italic", "start": 0, "length": 5 } ] }""";

        var root = await RoundTripAsync(File(TextBlock(text, formatting), version: "\"1.9\""));

        Assert.Equal("1.9", (string?)root[NotesFormat.PropertyName]);
        Assert.Equal("italic", (string?)SavedBlock(root)["formatting"]!["marks"]![0]!["kind"]);
    }

    [Fact]
    public async Task ANewerMajorFile_StaysReadOnly_WithFormattingPresent()
    {
        const string text = "Major";
        var formatting = $$"""{ "version": 1, "textHash": "{{Hash(text)}}", "marks": [ { "kind": "bold", "start": 0, "length": 5 } ] }""";
        var json = File(TextBlock(text, formatting), version: "\"2.0\"");
        await System.IO.File.WriteAllTextAsync(NotesPath, json);

        var store = new JsonNotesStore(NotesPath);
        var state = await store.LoadAsync();

        Assert.True(state.IsReadOnlyFutureFormat);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(state));
        Assert.Equal(json, await System.IO.File.ReadAllTextAsync(NotesPath));
    }

    // ------------------------------------------------------------------ the converter

    [Fact]
    public void Converter_WritesTheCanonicalShape()
    {
        var formatting = TextFormatting.Create(
            [NoteTextMark.Bold(0, 2), NoteTextMark.FontSize(2, 2, 13.5)],
            [new NoteParagraphFormat { Index = 0, Align = "right" }], TextUnits.FromProse("abcd"));
        var json = JsonSerializer.Serialize(NoteTextFormatting.From(formatting, "abcd", false));

        Assert.Equal(
            $$"""{"version":1,"textHash":"{{Hash("abcd")}}","marks":[{"kind":"bold","start":0,"length":2},{"kind":"fontSize","start":2,"length":2,"points":13.5}],"paragraphs":[{"index":0,"align":"right"}]}""",
            json);
    }
}
