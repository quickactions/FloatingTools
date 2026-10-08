using System.IO;
using FloatingTools.App.Models;

namespace FloatingTools.App.Notes;

/// <summary>Asset identifiers never become display names.</summary>
public static class ImageTitlePolicy
{
    public static string? Normalize(string? title) => string.IsNullOrWhiteSpace(title) ? null : title.Trim();
    public static string? FromFile(string originalPath) => Normalize(Path.GetFileNameWithoutExtension(originalPath));
    public static string GetDisplayTitle(NoteDocument note, ImageNoteBlock image)
    {
        if (Normalize(image.Title) is { } title) return title;
        var images = note.Blocks.OfType<ImageNoteBlock>().ToList();
        return $"Image {Math.Max(1, images.FindIndex(block => block.Id == image.Id) + 1)}";
    }
    public static string NextScreenshotTitle(NoteDocument note)
    {
        var used = note.Blocks.OfType<ImageNoteBlock>().Select(image => GetDisplayTitle(note, image))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var number = 1; ; number++)
        {
            var candidate = number == 1 ? "Screenshot" : $"Screenshot {number}";
            if (!used.Contains(candidate)) return candidate;
        }
    }
    internal static void RefreshDisplayTitles(NoteDocument note)
    {
        foreach (var image in note.Blocks.OfType<ImageNoteBlock>()) image.DisplayTitle = GetDisplayTitle(note, image);
    }
}
