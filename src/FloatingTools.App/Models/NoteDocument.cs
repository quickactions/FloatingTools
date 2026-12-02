using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.ObjectModel;
using FloatingTools.App.Services.Selection;

namespace FloatingTools.App.Models;

public partial class NoteDocument : ObservableObject, ISelectableItem
{
    public Guid Id { get; set; }

    [ObservableProperty]
    private string _title = "Untitled note";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Content { get; set; }

    public ObservableCollection<NoteBlock> Blocks { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public bool IsTemporary { get; set; }

    public bool HasManualTitle { get; set; }

    // Retained only so notes written by the first Notes MVP can be migrated safely.
    public bool IsTitleLocked { get; set; }

    [JsonIgnore]
    [ObservableProperty]
    private bool _isActive;

    [JsonIgnore]
    [ObservableProperty]
    private bool _isRenaming;

    /// <summary>Selected in the Notes list (never saved).</summary>
    [property: JsonIgnore]
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Note properties written by a newer build; kept and written back unchanged.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class NotesStorageState
{
    public List<NoteDocument> Notes { get; set; } = [];

    public Guid? LastOpenedNoteId { get; set; }

    /// <summary>
    /// Root properties this build does not understand, kept and written back unchanged.
    /// The file's format version ("formatVersion") also lives here: the store reads and
    /// writes it, whatever JSON a newer build used for it (see NotesFormat).
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>
    /// Set by the store when the file declares a newer major format than this build
    /// supports: the notes may be read, but nothing is written.
    /// </summary>
    [JsonIgnore]
    public bool IsReadOnlyFutureFormat { get; set; }
}
