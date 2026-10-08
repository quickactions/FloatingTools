using System.IO;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Views;

/// <summary>Frozen display data; navigation never changes the source note.</summary>
public sealed record ImageViewerItem(Guid BlockId, string AssetPath, string DisplayTitle)
{
    public static IReadOnlyList<ImageViewerItem> Snapshot(NoteDocument note) =>
        Array.AsReadOnly(note.Blocks.OfType<ImageNoteBlock>()
            .Where(image => !string.IsNullOrWhiteSpace(image.AssetPath) && File.Exists(image.AssetPath))
            .Select(image => new ImageViewerItem(image.Id, image.AssetPath,
                ImageTitlePolicy.GetDisplayTitle(note, image)))
            .ToArray());
}
