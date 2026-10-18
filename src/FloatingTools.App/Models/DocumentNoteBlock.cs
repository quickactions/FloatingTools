using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FloatingTools.App.Models;

/// <summary>
/// N9: a document the note owns — a copy of a file (a PDF) in the Notes asset store, shown
/// as a card and opened in the system's app only on request. The original file's location
/// is never part of the note: after the copy, only its name is kept, for display.
///
/// Persisted as <c>{ "$type": "document", "assetFileName": "…pdf", "fileName": "Lecture.pdf",
/// "kind": "pdf", "size": 12345 }</c>; properties of a newer build travel in
/// <see cref="NoteBlock.ExtensionData"/>. The resolved path and availability are derived,
/// never saved.
/// </summary>
public sealed partial class DocumentNoteBlock : NoteBlock
{
    public const string PdfKind = "pdf";

    /// <summary>The Notes-owned copy: a file name inside the Notes asset store, never a path.</summary>
    public string AssetFileName { get; set; } = string.Empty;

    /// <summary>The name the user knows the document by (the original file name), for display only.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>What the document is: "pdf". A string, so a kind written by a newer build still loads.</summary>
    public string Kind { get; set; } = PdfKind;

    /// <summary>The stored copy's size in bytes (0: unknown).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long Size { get; set; }

    /// <summary>Where the stored copy is, resolved inside the asset store (empty when its name is not valid).</summary>
    [property: JsonIgnore]
    [ObservableProperty]
    private string _assetPath = string.Empty;

    /// <summary>Whether the stored copy exists (checked on load and before opening).</summary>
    [property: JsonIgnore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isAvailable = true;

    [property: JsonIgnore]
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The name shown on the card, in search and in exports: a file name only, never a folder.</summary>
    [JsonIgnore]
    public string DisplayName => System.IO.Path.GetFileName(FileName?.Trim() ?? string.Empty) is { Length: > 0 } name ? name : "Document";

    /// <summary>"PDF · 1.2 MB", or that the copy is missing.</summary>
    [JsonIgnore]
    public string StatusText => !IsAvailable
        ? "Document unavailable"
        : Size > 0 ? $"{KindLabel} · {FormatSize(Size)}" : KindLabel;

    [JsonIgnore]
    public string KindLabel => string.Equals(Kind, PdfKind, StringComparison.OrdinalIgnoreCase)
        ? "PDF"
        : string.IsNullOrWhiteSpace(Kind) ? "Document" : Kind.Trim().ToUpperInvariant();

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MB",
        _ => $"{bytes / (1024d * 1024 * 1024):0.##} GB"
    };
}
