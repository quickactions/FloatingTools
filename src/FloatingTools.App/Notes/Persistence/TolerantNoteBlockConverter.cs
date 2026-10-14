using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using FloatingTools.App.Models;

namespace FloatingTools.App.Notes.Persistence;

/// <summary>
/// Reads and writes note blocks through the model's own polymorphic contract, except that
/// a block whose "$type" this build does not know (or that has none) becomes an
/// <see cref="UnknownNoteBlock"/> holding its complete JSON, written back as it was.
/// A block of a KNOWN type that does not fit its contract is still an error: a newer build
/// that changes a known block incompatibly must raise the major format version.
/// </summary>
public sealed class TolerantNoteBlockConverter(JsonSerializerOptions contract) : JsonConverter<NoteBlock>
{
    private static readonly HashSet<string> KnownTypes = typeof(NoteBlock)
        .GetCustomAttributes<JsonDerivedTypeAttribute>()
        .Select(attribute => attribute.TypeDiscriminator as string)
        .OfType<string>()
        .ToHashSet(StringComparer.Ordinal);

    public override NoteBlock? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A note block must be a JSON object.");

        if (Discriminator(reader) is { } type && KnownTypes.Contains(type))
            return JsonSerializer.Deserialize<NoteBlock>(ref reader, contract);

        using var document = JsonDocument.ParseValue(ref reader);
        return new UnknownNoteBlock(document.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, NoteBlock value, JsonSerializerOptions options)
    {
        if (value is UnknownNoteBlock unknown)
        {
            unknown.Raw.WriteTo(writer);
            return;
        }

        JsonSerializer.Serialize(writer, value, typeof(NoteBlock), contract);
    }

    // The "$type" of the object starting at the reader, found on a copy (the reader itself
    // does not move). It is the first property in every file this app writes.
    private static string? Discriminator(Utf8JsonReader reader)
    {
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isType = reader.ValueTextEquals("$type");
            if (!reader.Read()) return null;
            if (isType) return reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            reader.Skip();
        }

        return null;
    }
}
