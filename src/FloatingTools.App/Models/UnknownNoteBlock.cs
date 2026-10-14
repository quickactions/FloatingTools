using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloatingTools.App.Models;

/// <summary>
/// A block written by a newer FloatingTools that this build does not understand. It keeps
/// the block's complete JSON object (its "$type" and everything else) and writes it back
/// unchanged; nothing here interprets, migrates, or edits it. It occupies its place in the
/// note, shows a compatibility card, and is only ever removed by an explicit user action.
/// </summary>
public sealed class UnknownNoteBlock : NoteBlock
{
    public UnknownNoteBlock(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("An unknown block is a JSON object.", nameof(raw));

        // Owns its own copy: the document it came from may be disposed.
        Raw = raw.Clone();
        if (Raw.TryGetProperty("$type", out var type) && type.ValueKind == JsonValueKind.String)
            TypeName = type.GetString();

        // The id (when it has a valid one) keeps the block identifiable during a session.
        // It is never written: the raw object is.
        Id = Raw.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var guid)
            ? guid
            : Guid.NewGuid();
    }

    /// <summary>The same block (undo snapshots): the raw JSON is immutable, so it is shared.</summary>
    public UnknownNoteBlock(UnknownNoteBlock other)
    {
        Raw = other.Raw;
        TypeName = other.TypeName;
        Id = other.Id;
    }

    /// <summary>The block's complete JSON object, exactly as read.</summary>
    [JsonIgnore]
    public JsonElement Raw { get; }

    /// <summary>The block's "$type", when it has one (for diagnostics and the card's tooltip).</summary>
    [JsonIgnore]
    public string? TypeName { get; }
}
