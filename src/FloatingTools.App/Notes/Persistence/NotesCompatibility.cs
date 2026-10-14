using System.Text.Json;
using System.IO;
using System.Text.Json.Serialization.Metadata;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Notes.Persistence;

/// <summary>
/// The rules that keep data written by a newer build: what counts as content, which text
/// blocks may be joined, how preserved data is copied, and which assets it may still use.
/// </summary>
public static class NotesCompatibility
{
    /// <summary>What exports show for an unknown block (they cannot export what they cannot read).</summary>
    public const string ExportPlaceholder = "Content from a newer version of FloatingTools (not exported)";

    /// <summary>The serializer options for notes.json: the model's contract plus unknown-block tolerance.</summary>
    public static JsonSerializerOptions CreateSerializerOptions()
    {
        var contract = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            AllowOutOfOrderMetadataProperties = true,
        };
        // The outer options hand NoteBlock to the tolerant converter, which uses the
        // contract (attributes and all) for the types it knows. Its polymorphism metadata
        // belongs to that inner contract only.
        var options = new JsonSerializerOptions(contract)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers =
                {
                    typeInfo =>
                    {
                        if (typeInfo.Type == typeof(NoteBlock)) typeInfo.PolymorphismOptions = null;
                    }
                }
            }
        };
        options.Converters.Add(new TolerantNoteBlockConverter(contract));
        return options;
    }

    public static bool HasExtensionData(Dictionary<string, JsonElement>? data) => data is { Count: > 0 };

    /// <summary>A copy of preserved properties (their values are immutable, so they are shared).</summary>
    public static Dictionary<string, JsonElement>? Copy(Dictionary<string, JsonElement>? data) =>
        data is null ? null : new Dictionary<string, JsonElement>(data, data.Comparer);

    /// <summary>
    /// True when a note holds anything a newer build wrote that this one cannot see: an
    /// unknown block, or preserved properties on the note, its blocks or its links. Such a
    /// note is never dropped as empty.
    /// </summary>
    public static bool HasPreservedContent(NoteDocument note) =>
        HasExtensionData(note.ExtensionData) || note.Blocks.Any(HasPreservedContent);

    public static bool HasPreservedContent(NoteBlock block) =>
        block is UnknownNoteBlock
        || HasExtensionData(block.ExtensionData)
        || block is LinkListNoteBlock links && links.Items.Any(item => HasExtensionData(item.ExtensionData));

    /// <summary>
    /// Whether two adjacent text blocks may become one. Never across a kept boundary, and
    /// never when either carries preserved properties or formatting this build cannot read:
    /// their meaning may depend on that block's own text (a newer build's ranges, for
    /// example), which joining would silently shift. Formatting this build understands is
    /// joined with the text (TextBlockFormatting.Join).
    /// </summary>
    public static bool CanJoin(TextNoteBlock previous, TextNoteBlock current) =>
        !current.PreserveBoundaryBefore
        && !HasExtensionData(previous.ExtensionData)
        && !HasExtensionData(current.ExtensionData)
        && !TextBlockFormatting.HasOpaqueFormatting(previous)
        && !TextBlockFormatting.HasOpaqueFormatting(current);

    /// <summary>
    /// The JSON this build keeps without understanding: unknown blocks and every preserved
    /// property, on the blocks given and their links.
    /// </summary>
    public static IEnumerable<JsonElement> PreservedJson(IEnumerable<NoteBlock> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is UnknownNoteBlock unknown) yield return unknown.Raw;
            foreach (var value in Values(block.ExtensionData)) yield return value;
            if (block is LinkListNoteBlock links)
                foreach (var item in links.Items)
                    foreach (var value in Values(item.ExtensionData)) yield return value;
        }
    }

    public static IEnumerable<JsonElement> Values(Dictionary<string, JsonElement>? data) =>
        data?.Values ?? Enumerable.Empty<JsonElement>();

    /// <summary>
    /// Whether preserved JSON may refer to an asset. This build cannot know how a newer one
    /// refers to its files, so any mention of the asset's name (its GUID stem, with or
    /// without extension or folder) counts. Erring this way only ever keeps a file.
    /// </summary>
    public static bool MayReferenceAsset(IEnumerable<JsonElement> preserved, string assetFileName)
    {
        var stem = Path.GetFileNameWithoutExtension(assetFileName);
        if (string.IsNullOrWhiteSpace(stem)) return true;
        return preserved.Any(json => json.GetRawText().Contains(stem, StringComparison.OrdinalIgnoreCase));
    }
}
