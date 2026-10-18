using System.Collections.ObjectModel;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Persistence;

namespace FloatingTools.Tests.Notes;

/// <summary>N9: the document block model — its saved form, its copies (undo), and its asset.</summary>
public sealed class DocumentNoteBlockTests
{
    private static readonly JsonSerializerOptions Options = NotesCompatibility.CreateSerializerOptions();

    private static DocumentNoteBlock Sample() => new()
    {
        AssetFileName = "0123456789abcdef0123456789abcdef.pdf",
        FileName = "Probability Lecture.pdf",
        Size = 123456
    };

    [Fact]
    public void ItSaves_AsADocumentBlock_WithItsNameAndAssetOnly()
    {
        var json = JsonSerializer.Serialize<NoteBlock>(Sample(), Options);
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;

        Assert.Equal("document", root.GetProperty("$type").GetString());
        Assert.Equal("0123456789abcdef0123456789abcdef.pdf", root.GetProperty("assetFileName").GetString());
        Assert.Equal("Probability Lecture.pdf", root.GetProperty("fileName").GetString());
        Assert.Equal("pdf", root.GetProperty("kind").GetString());
        Assert.Equal(123456, root.GetProperty("size").GetInt64());
        foreach (var derived in new[] { "assetPath", "isAvailable", "isSelected", "displayName", "statusText", "kindLabel" })
            Assert.False(root.TryGetProperty(derived, out _), derived);
    }

    [Fact]
    public void ItLoadsBack_AsAKnownBlock_KeepingUnknownProperties()
    {
        var json = """{ "$type": "document", "id": "5a000000-0000-4000-8000-0000000000d1", "assetFileName": "a.pdf", "fileName": "a.pdf", "kind": "pdf", "pages": 12 }""";

        var block = Assert.IsType<DocumentNoteBlock>(JsonSerializer.Deserialize<NoteBlock>(json, Options));

        Assert.Equal("a.pdf", block.AssetFileName);
        Assert.Equal(0, block.Size);
        Assert.Equal(12, block.ExtensionData!["pages"].GetInt32());
        using var written = JsonDocument.Parse(JsonSerializer.Serialize<NoteBlock>(block, Options));
        Assert.Equal(12, written.RootElement.GetProperty("pages").GetInt32());
    }

    [Fact]
    public void AKindOfANewerBuild_StillLoads()
    {
        var block = Assert.IsType<DocumentNoteBlock>(JsonSerializer.Deserialize<NoteBlock>(
            """{ "$type": "document", "assetFileName": "a.epub", "fileName": "Book.epub", "kind": "epub" }""", Options));

        Assert.Equal("epub", block.Kind);
        Assert.Equal("EPUB", block.KindLabel);
    }

    [Fact]
    public void ACopy_ForUndo_CarriesEverything()
    {
        var original = Sample();
        original.ExtensionData = new() { ["future"] = JsonDocument.Parse("1").RootElement.Clone() };
        original.AssetPath = @"C:\store\x.pdf";
        original.IsAvailable = false;
        var editor = new ActiveNoteEditor(TimeSpan.FromHours(1));

        var copy = Assert.IsType<DocumentNoteBlock>(editor.CloneBlock(original));

        Assert.NotSame(original, copy);
        Assert.Equal(original.Id, copy.Id);
        Assert.Equal(original.AssetFileName, copy.AssetFileName);
        Assert.Equal(original.FileName, copy.FileName);
        Assert.Equal(original.Kind, copy.Kind);
        Assert.Equal(original.Size, copy.Size);
        Assert.Equal(original.AssetPath, copy.AssetPath);
        Assert.False(copy.IsAvailable);
        Assert.NotSame(original.ExtensionData, copy.ExtensionData);
        Assert.True(copy.ExtensionData!.ContainsKey("future"));
    }

    [Fact]
    public void ItsAsset_IsOwnedLikeAnImage_InTheNoteAndInUndoHistory()
    {
        var editor = new ActiveNoteEditor(TimeSpan.FromHours(1));
        var document = Sample();
        var note = new NoteDocument
        {
            Id = Guid.NewGuid(),
            Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock(), document, new ImageNoteBlock { AssetFileName = "img.png" }])
        };
        editor.Subscribe(note);

        Assert.Equal(["0123456789abcdef0123456789abcdef.pdf", "img.png"], editor.GetAssetNames(note).Order());
        Assert.NotNull(editor.DeleteDocument(note, document, 30));
        Assert.DoesNotContain(document.AssetFileName, editor.GetAssetNames(note));
        Assert.Contains(document.AssetFileName, editor.GetReferencedUndoAssetNames());
        Assert.Contains(document.AssetFileName, editor.DiscardUndoHistory(note.Id));
    }

    [Theory]
    [InlineData("Lecture.pdf", "Lecture.pdf")]
    [InlineData(@"C:\Users\someone\Desktop\Lecture.pdf", "Lecture.pdf")] // a tampered name never shows a folder
    [InlineData("", "Document")]
    [InlineData("   ", "Document")]
    public void TheShownName_IsAFileNameOnly(string fileName, string shown) =>
        Assert.Equal(shown, new DocumentNoteBlock { FileName = fileName }.DisplayName);

    [Theory]
    [InlineData(0, "PDF")]
    [InlineData(900, "PDF · 900 B")]
    [InlineData(2048, "PDF · 2 KB")]
    [InlineData(5L * 1024 * 1024 + 300 * 1024, "PDF · 5.3 MB")]
    public void TheStatus_IsKindAndSize(long size, string status) =>
        Assert.Equal(status, new DocumentNoteBlock { Size = size }.StatusText);

    [Fact]
    public void AMissingCopy_SaysSo() =>
        Assert.Equal("Document unavailable", new DocumentNoteBlock { Size = 10, IsAvailable = false }.StatusText);
}
