using FloatingTools.App.Models;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed class ImageViewerGalleryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"gallery-{Guid.NewGuid():N}");
    public ImageViewerGalleryTests() => Directory.CreateDirectory(_folder);
    private ImageNoteBlock Image(string? title = null, bool collapsed = false)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, [1]); // Snapshot only checks existence; decoding belongs to WPF.
        return new ImageNoteBlock { AssetPath = path, Title = title, IsCollapsed = collapsed };
    }

    [Fact]
    public void SnapshotUsesOnlyImagesInBlockOrderIncludingCollapsedAndSkipsMissing()
    {
        var first = Image();
        var missing = new ImageNoteBlock { AssetPath = Path.Combine(_folder, "missing.png") };
        var middle = Image("Dropped diagram", true);
        var last = Image();
        var note = new NoteDocument { Blocks = [new TextNoteBlock(), first, new LinkListNoteBlock(),
            missing, middle, new LinkNoteBlock(), last] };
        var items = ImageViewerItem.Snapshot(note);
        Assert.Equal(new[] { first.Id, middle.Id, last.Id }, items.Select(item => item.BlockId));
        Assert.Equal(new[] { "Image 1", "Dropped diagram", "Image 4" }, items.Select(item => item.DisplayTitle));
        Assert.Equal(1, items.ToList().FindIndex(item => item.BlockId == middle.Id));
        Assert.True(middle.IsCollapsed);
        Assert.DoesNotContain(items, item => item.BlockId == missing.Id);
        Assert.All(items, item => Assert.DoesNotContain(Path.GetFileName(item.AssetPath), item.DisplayTitle));
    }

    [Fact]
    public void SnapshotFreezesTitlesPathsAndOrder()
    {
        var first = Image("Renamed מדריך"); var second = Image();
        var note = new NoteDocument { Blocks = [first, second] };
        var items = ImageViewerItem.Snapshot(note);
        var path = first.AssetPath;
        first.Title = "Later"; first.AssetPath = "later.png";
        note.Blocks.Clear();
        Assert.Equal("Renamed מדריך", items[0].DisplayTitle);
        Assert.Equal(path, items[0].AssetPath);
        Assert.Equal("Image 2", items[1].DisplayTitle);
        Assert.Equal(2, items.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("missing.png")]
    public void NoValidImageProducesEmptySnapshot(string? path)
    {
        var note = new NoteDocument { Blocks = [new TextNoteBlock(), new ImageNoteBlock { AssetPath = path! }] };
        Assert.Empty(ImageViewerItem.Snapshot(note));
    }

    public void Dispose() => Directory.Delete(_folder, true);
}
