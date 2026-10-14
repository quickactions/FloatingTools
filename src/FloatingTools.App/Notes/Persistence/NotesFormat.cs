using System.Globalization;
using System.Text.Json;

namespace FloatingTools.App.Notes.Persistence;

/// <summary>
/// The Notes file format version, "major.minor", in the root property "formatVersion".
///
/// A file without it is the pre-versioning format, 1.0. A newer MINOR version only adds
/// data that tolerant builds keep (unknown blocks, unknown properties), so it is read and
/// written normally, and keeps its higher version when written. A newer MAJOR version may
/// mean anything, so it is opened read-only and never written. A version value this build
/// cannot read at all is treated like a newer major: never overwritten.
/// </summary>
public readonly record struct NotesFormat(int Major, int Minor) : IComparable<NotesFormat>
{
    public const string PropertyName = "formatVersion";

    /// <summary>Files written before format versions existed.</summary>
    public static NotesFormat Legacy { get; } = new(1, 0);

    /// <summary>
    /// What this build writes: 1.1 added tolerant blocks/properties and the version itself;
    /// 1.2 adds text formatting (the additive "formatting" property of text blocks, which a
    /// 1.1 build keeps as an unknown property, and whose text fingerprint marks it stale once
    /// such a build edits the text).
    /// </summary>
    public static NotesFormat Current { get; } = new(1, 2);

    /// <summary>A newer major format, or a version this build cannot read.</summary>
    public static NotesFormat Unreadable { get; } = new(int.MaxValue, 0);

    public bool IsSupported => Major <= Current.Major;

    public int CompareTo(NotesFormat other) =>
        Major != other.Major ? Major.CompareTo(other.Major) : Minor.CompareTo(other.Minor);

    public static bool operator <(NotesFormat left, NotesFormat right) => left.CompareTo(right) < 0;
    public static bool operator >(NotesFormat left, NotesFormat right) => left.CompareTo(right) > 0;
    public static bool operator <=(NotesFormat left, NotesFormat right) => left.CompareTo(right) <= 0;
    public static bool operator >=(NotesFormat left, NotesFormat right) => left.CompareTo(right) >= 0;

    public override string ToString() => $"{Major}.{Minor}";

    /// <summary>The version to write after reading <paramref name="loaded"/>: never lower than what was read.</summary>
    public static NotesFormat ToWrite(NotesFormat loaded) => loaded > Current && loaded.Major == Current.Major ? loaded : Current;

    /// <summary>"1.1" (or the number 1, 1.1): anything else is <see cref="Unreadable"/>.</summary>
    public static NotesFormat Parse(JsonElement value)
    {
        string? text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        if (text is null) return Unreadable;
        var parts = text.Trim().Split('.');
        if (parts.Length is < 1 or > 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || major < 1)
            return Unreadable;
        var minor = 0;
        if (parts.Length == 2 && !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor))
            return Unreadable;
        return new NotesFormat(major, minor);
    }

    /// <summary>
    /// The file's declared format, read from the root object without materializing the
    /// notes. Throws <see cref="JsonException"/> for malformed JSON.
    /// </summary>
    public static NotesFormat Peek(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("The notes file is not a JSON object.");
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isVersion = reader.ValueTextEquals(PropertyName);
            if (!reader.Read()) break;
            if (isVersion)
            {
                using var value = JsonDocument.ParseValue(ref reader);
                return Parse(value.RootElement);
            }

            reader.Skip();
        }

        return Legacy;
    }

    public JsonElement ToJson() => JsonSerializer.SerializeToElement(ToString());
}
