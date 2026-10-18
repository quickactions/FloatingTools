using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Models;

/// <summary>
/// A note's content unit. Block types this build does not know load as
/// <see cref="UnknownNoteBlock"/> (see TolerantNoteBlockConverter), so they are not part of
/// this list.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(TextNoteBlock), "text")]
[JsonDerivedType(typeof(ImageNoteBlock), "image")]
[JsonDerivedType(typeof(LinkListNoteBlock), "linkList")]
[JsonDerivedType(typeof(LinkNoteBlock), "link")]
[JsonDerivedType(typeof(FormulaNoteBlock), "formula")]
[JsonDerivedType(typeof(DocumentNoteBlock), "document")]
public abstract partial class NoteBlock : ObservableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Properties written by a newer build that this one does not understand. They are
    /// kept and written back unchanged; every copy of a block (undo snapshots, restores)
    /// carries them along. Never edited by this build.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public partial class TextNoteBlock : NoteBlock, IJsonOnDeserializing, IJsonOnDeserialized
{
    private bool _deserializing;

    [ObservableProperty]
    private string _text = string.Empty;

    public bool PreserveBoundaryBefore { get; set; }

    // Persistence compatibility metadata, read and discarded by migration.
    [JsonPropertyName("links")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<NoteHyperlink>? LegacyLinks { get; set; }

    /// <summary>
    /// What the user typed for inline formulas whose source is not their LaTeX (for example
    /// shorthand). The formulas themselves live in <see cref="Text"/> as $latex$ spans;
    /// entries are matched to them by LaTeX in order (see InlineMathText). Absent for
    /// text without such formulas; older builds ignore it and keep the LaTeX.
    /// </summary>
    [JsonPropertyName("mathInputs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InlineMathInput>? MathInputs { get; set; }

    /// <summary>
    /// True when <see cref="Text"/> uses inline-math escape semantics (a backslash run before
    /// '$' or '(' means literal backslashes, an odd leftover escapes). Written only when plain
    /// text cannot represent the content; all older text is read literally.
    /// </summary>
    [JsonPropertyName("mathEscapes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MathEscapes { get; set; }

    /// <summary>
    /// Character and paragraph formatting (N5), additive to <see cref="Text"/>: older builds
    /// keep it as an unknown property and show the plain text. It describes exactly the text
    /// it was written for (<see cref="NoteTextFormatting.TextHash"/>): writers set it (with the
    /// math metadata) before <see cref="Text"/>, and text it does not describe drops it, so
    /// formatting can never be applied to text it was not made for (an edit in the legacy
    /// TextBox editor, or by a build that keeps formatting without understanding it).
    /// Formatting of a newer build (opaque) is never dropped or interpreted here.
    /// </summary>
    [ObservableProperty]
    [property: JsonPropertyName("formatting")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private NoteTextFormatting? _formatting;

    partial void OnTextChanged(string value)
    {
        if (!_deserializing) DropStaleFormatting();
    }

    void IJsonOnDeserializing.OnDeserializing() => _deserializing = true;

    void IJsonOnDeserialized.OnDeserialized()
    {
        _deserializing = false;
        DropStaleFormatting();
    }

    private void DropStaleFormatting()
    {
        if (Formatting is { IsOpaque: false } formatting && !formatting.Describes(Text, MathEscapes)) Formatting = null;
    }
}

/// <summary>
/// One inline formula's original input. <see cref="Kind"/> is a string so inputs written
/// by a newer build (for example a future "ai" kind) load and round-trip unchanged.
/// </summary>
public sealed record InlineMathInput(string Latex, string Input, string Kind = InlineMathInput.ShorthandKind)
{
    public const string ShorthandKind = "shorthand";

    /// <summary>Placeholder for a LaTeX-typed formula that precedes an identical one with an input.</summary>
    public const string LatexKind = "latex";
}

public sealed class NoteHyperlink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Start { get; set; }
    public int Length { get; set; }
    public string Url { get; set; } = string.Empty;
    [JsonIgnore] public int End => Start + Length;
}

public partial class ImageNoteBlock : NoteBlock
{
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ObservableProperty] private string? _title;

    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    [ObservableProperty] private bool _isCollapsed;

    [property: JsonIgnore]
    [ObservableProperty] private string _displayTitle = "Image 1";

    [property: JsonIgnore]
    [ObservableProperty] private bool _isRenamingTitle;

    [property: JsonIgnore]
    [ObservableProperty] private string _titleDraft = string.Empty;

    public string AssetFileName { get; set; } = string.Empty;

    public double NaturalWidth { get; set; }

    public double NaturalHeight { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutWidth))]
    [NotifyPropertyChangedFor(nameof(LayoutHeight))]
    private double _displayWidth;

    [property: JsonIgnore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutWidth))]
    private double? _previewWidth;

    [property: JsonIgnore]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutHeight))]
    private double? _previewHeight;

    [property: JsonIgnore]
    [ObservableProperty]
    private string _assetPath = string.Empty;

    [property: JsonIgnore]
    [ObservableProperty]
    private bool _isSelected;

    [JsonIgnore]
    public double AspectRatio => NaturalWidth > 0 && NaturalHeight > 0
        ? NaturalWidth / NaturalHeight
        : 1;

    [JsonIgnore]
    public double LayoutWidth => PreviewWidth is { } preview
        && double.IsFinite(preview)
        && preview > 0
            ? preview
            : DisplayWidth;

    [JsonIgnore]
    public double LayoutHeight => PreviewHeight is { } preview
        && double.IsFinite(preview)
        && preview > 0
            ? preview
            : LayoutWidth / AspectRatio;

    public void SetResizePreview(double? width)
    {
        if (width is not { } value || !double.IsFinite(value) || value <= 0)
        {
            PreviewWidth = null;
            PreviewHeight = null;
            return;
        }

        PreviewWidth = value;
        PreviewHeight = value / AspectRatio;
    }

}

// Persistence compatibility DTO only. NotesMigrationPipeline converts every
// instance to plain TextNoteBlock content immediately after deserialization.
public sealed class LinkNoteBlock : NoteBlock
{
    public string Url { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;

    // Read-only compatibility fields for persisted formats that predate the
    // one-link-per-block model. They are cleared during document migration.
    [JsonPropertyName("links")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LegacyLinkNoteItem>? LegacyLinks { get; set; }

    [JsonPropertyName("displayText")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyDisplayText { get; set; }

}

public sealed class LegacyLinkNoteItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}
