using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;

namespace FloatingTools.Tests.Notes;

public sealed class NotesImageMetadataTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void LegacyImageLoadsAndDefaultMetadataIsOmitted()
    {
        var image = Assert.IsType<ImageNoteBlock>(JsonSerializer.Deserialize<NoteBlock>(
            "{\"$type\":\"image\",\"assetFileName\":\"private-guid.png\",\"displayWidth\":200}", Json));
        Assert.Null(image.Title);
        Assert.False(image.IsCollapsed);
        var json = JsonSerializer.Serialize<NoteBlock>(image, Json);
        Assert.DoesNotContain("\"title\"", json);
        Assert.DoesNotContain("isCollapsed", json);
        Assert.DoesNotContain("displayTitle", json);
        Assert.DoesNotContain("titleDraft", json);
        Assert.DoesNotContain("isRenamingTitle", json);
    }

    [Theory]
    [InlineData("diagram", true)]
    [InlineData("מדריך WPF", false)]
    public void MetadataRoundTripsAndClones(string title, bool collapsed)
    {
        var image = new ImageNoteBlock { Title = title, IsCollapsed = collapsed };
        var loaded = Assert.IsType<ImageNoteBlock>(JsonSerializer.Deserialize<NoteBlock>(
            JsonSerializer.Serialize<NoteBlock>(image, Json), Json));
        var clone = Assert.IsType<ImageNoteBlock>(new ActiveNoteEditor().CloneBlock(loaded));
        Assert.Equal(title, clone.Title);
        Assert.Equal(collapsed, clone.IsCollapsed);
        Assert.Equal(image.Id, clone.Id);
    }

    [Fact]
    public async Task StoreRoundTripPreservesTitleCollapseAndOldNotes()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"image-metadata-{Guid.NewGuid():N}");
        try
        {
            var store = new JsonNotesStore(Path.Combine(folder, "notes.json"));
            var note = new NoteDocument { Id = Guid.NewGuid(), Blocks = [new ImageNoteBlock { AssetFileName = "saved.png", Title = "Saved", IsCollapsed = true }] };
            await store.SaveAsync(new NotesStorageState { Notes = [note] });
            var loaded = Assert.Single((await store.LoadAsync()).Notes);
            var image = Assert.Single(loaded.Blocks.OfType<ImageNoteBlock>());
            Assert.Equal("Saved", image.Title);
            Assert.True(image.IsCollapsed);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("diagram.png", "diagram")]
    [InlineData("C:\\input\\my diagram.v2.final.png", "my diagram.v2.final")]
    [InlineData("מפה (2).jpg", "מפה (2)")]
    public void FileTitleUsesOriginalStem(string path, string expected) =>
        Assert.Equal(expected, ImageTitlePolicy.FromFile(path));

    [Fact]
    public void AutomaticNamesFollowImageOrderAndNeverUseAssets()
    {
        var first = new ImageNoteBlock { AssetFileName = $"{Guid.NewGuid():N}.png" };
        var second = new ImageNoteBlock();
        var custom = new ImageNoteBlock { Title = "My diagram" };
        var note = new NoteDocument { Blocks = [first, new TextNoteBlock(), second, custom] };
        var editor = new ActiveNoteEditor();
        editor.Subscribe(note);
        Assert.Equal("Image 1", first.DisplayTitle);
        Assert.Equal("Image 2", second.DisplayTitle);
        note.Blocks.Remove(first);
        Assert.Equal("Image 1", second.DisplayTitle);
        Assert.Equal("My diagram", custom.DisplayTitle);
        Assert.DoesNotContain(first.AssetFileName, first.DisplayTitle);
    }

    [Fact]
    public void ScreenshotPolicyIsReservedWithoutImplementingCapture()
    {
        var note = new NoteDocument { Blocks = [new ImageNoteBlock { Title = "Screenshot" },
            new ImageNoteBlock { Title = "Screenshot 2" }] };
        Assert.Equal("Screenshot 3", ImageTitlePolicy.NextScreenshotTitle(note));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyRenameRestoresAutomaticTitleWithOneUndo(string? title)
    {
        var image = new ImageNoteBlock { Title = "Custom" };
        var note = new NoteDocument { Blocks = [image] };
        var editor = new ActiveNoteEditor(); editor.Subscribe(note);
        Assert.NotNull(editor.RenameImage(note, image, title, 30));
        Assert.Null(image.Title);
        Assert.Equal("Image 1", image.DisplayTitle);
        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        Assert.Equal("Custom", Assert.Single(note.Blocks.OfType<ImageNoteBlock>()).Title);
        Assert.False(editor.CanUndoDocumentOperation(note));
        Assert.True(editor.TryRedoDocumentOperation(note, _ => { }));
        Assert.Null(Assert.Single(note.Blocks.OfType<ImageNoteBlock>()).Title);
    }

    [Fact]
    public void CollapseIsNotContentMutationOrHistoryAndDoesNotInvalidateUndo()
    {
        var image = new ImageNoteBlock();
        var note = new NoteDocument { Blocks = [new TextNoteBlock { Text = "Original" }, image] };
        var editor = new ActiveNoteEditor(); editor.Subscribe(note);
        var changes = 0; editor.NoteMutated += _ => changes++;
        image.IsCollapsed = true;
        Assert.Equal(0, changes);
        Assert.False(editor.HasUndoHistory(note));
        editor.InsertTextBlock(note, image, 30);
        image.IsCollapsed = false;
        image.IsCollapsed = true;
        Assert.True(editor.CanUndoDocumentOperation(note));
        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        Assert.True(Assert.Single(note.Blocks.OfType<ImageNoteBlock>()).IsCollapsed);
        var restored = Assert.Single(note.Blocks.OfType<ImageNoteBlock>());
        restored.IsCollapsed = false;
        Assert.True(editor.TryRedoDocumentOperation(note, _ => { }));
        Assert.False(Assert.Single(note.Blocks.OfType<ImageNoteBlock>()).IsCollapsed);
    }

    [Fact]
    public void DeletedImageRestoresSnapshotCollapseState()
    {
        var image = new ImageNoteBlock { Title = "Diagram", IsCollapsed = true };
        var note = new NoteDocument { Blocks = [new TextNoteBlock(), image] };
        var editor = new ActiveNoteEditor(); editor.Subscribe(note);
        editor.DeleteImage(note, image, 30);
        Assert.True(editor.TryUndoDocumentOperation(note, _ => { }));
        var restored = Assert.Single(note.Blocks.OfType<ImageNoteBlock>());
        Assert.True(restored.IsCollapsed);
        Assert.Equal("Diagram", restored.Title);
    }

    [Fact]
    public void RenameNeverPermitsStaleTextUndo()
    {
        var text = new TextNoteBlock { Text = "before" };
        var image = new ImageNoteBlock();
        var note = new NoteDocument { Blocks = [text, image] };
        var editor = new ActiveNoteEditor(); editor.Subscribe(note);
        editor.RenameImage(note, image, "Diagram", 30);
        text.Text = "newer text";
        image.IsCollapsed = true;
        Assert.False(editor.TryUndoDocumentOperation(note, _ => { }));
        Assert.Equal("newer text", text.Text);
    }
}
