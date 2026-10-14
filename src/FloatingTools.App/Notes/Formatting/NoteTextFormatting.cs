using System.Text.Json;
using System.Text.Json.Serialization;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// A text block's formatting as saved (the "formatting" property of a text block). The text
/// itself stays the canonical content; this only adds to it, so a build without formatting
/// support shows the plain text and keeps this property as an unknown one.
///
/// <code>
/// "formatting": {
///   "version": 1,
///   "textHash": "fnv1a64:…",          // the exact text (and escape flag) these ranges describe
///   "marks": [ { "kind": "bold", "start": 0, "length": 5 }, … ],
///   "paragraphs": [ { "index": 1, "align": "center" } ]
/// }
/// </code>
///
/// Reading never fails: a newer formatting version, or a value of another shape, is kept
/// whole (<see cref="Opaque"/>), never shown, and written back unchanged; marks and paragraphs
/// that cannot be positioned are dropped; unknown properties are kept at every level.
/// Formatting whose <see cref="TextHash"/> does not match the block's text describes text that
/// has since changed (edited by a build that did not understand it) and is never applied.
/// </summary>
[JsonConverter(typeof(NoteTextFormattingJsonConverter))]
public sealed class NoteTextFormatting
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public string? TextHash { get; init; }
    public IReadOnlyList<NoteTextMark> Marks { get; init; } = [];
    public IReadOnlyList<NoteParagraphFormat> Paragraphs { get; init; } = [];

    /// <summary>Top-level properties this build does not understand.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Extra { get; init; }

    /// <summary>The whole value, kept as read, when this build cannot interpret it.</summary>
    public JsonElement? Opaque { get; init; }

    public bool IsOpaque => Opaque is not null;

    /// <summary>True when these ranges were written for exactly this text.</summary>
    public bool Describes(string text, bool escapes) =>
        !IsOpaque && TextHash is not null && string.Equals(TextHash, TextFingerprint.Of(text, escapes), StringComparison.Ordinal);

    /// <summary>The runtime formatting for content <paramref name="units"/> (normalized against it).</summary>
    public TextFormatting ToFormatting(TextUnits units) =>
        IsOpaque ? TextFormatting.Empty : TextFormatting.Create(Marks, Paragraphs, units, Extra);

    /// <summary>What to save for <paramref name="formatting"/> of this text: null when there is nothing.</summary>
    public static NoteTextFormatting? From(TextFormatting formatting, string text, bool escapes) =>
        formatting.IsEmpty
            ? null
            : new NoteTextFormatting
            {
                TextHash = TextFingerprint.Of(text, escapes),
                Marks = formatting.Marks,
                Paragraphs = formatting.Paragraphs,
                Extra = formatting.RootExtra
            };
}

/// <summary>The tolerant reader and canonical writer of <see cref="NoteTextFormatting"/>.</summary>
public sealed class NoteTextFormattingJsonConverter : JsonConverter<NoteTextFormatting>
{
    private const string VersionName = "version";
    private const string TextHashName = "textHash";
    private const string MarksName = "marks";
    private const string ParagraphsName = "paragraphs";
    private const string KindName = "kind";
    private const string StartName = "start";
    private const string LengthName = "length";
    private const string UrlName = "url";
    private const string PointsName = "points";
    private const string FamilyName = "family";
    private const string IndexName = "index";
    private const string AlignName = "align";

    public override NoteTextFormatting? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        using var document = JsonDocument.ParseValue(ref reader);
        return Parse(document.RootElement);
    }

    /// <summary>Never throws: what cannot be understood is kept or dropped as documented.</summary>
    public static NoteTextFormatting Parse(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return new NoteTextFormatting { Opaque = value.Clone() };

        var version = NoteTextFormatting.CurrentVersion;
        if (value.TryGetProperty(VersionName, out var versionValue)
            && (versionValue.ValueKind != JsonValueKind.Number || !versionValue.TryGetInt32(out version)
                || version < 1 || version > NoteTextFormatting.CurrentVersion))
            return new NoteTextFormatting { Opaque = value.Clone() };

        string? hash = null;
        var marks = new List<NoteTextMark>();
        var paragraphs = new List<NoteParagraphFormat>();
        Dictionary<string, JsonElement>? extra = null;
        foreach (var property in value.EnumerateObject())
        {
            switch (property.Name)
            {
                case VersionName:
                    break;
                case TextHashName:
                    hash = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                    break;
                case MarksName when property.Value.ValueKind == JsonValueKind.Array:
                    foreach (var item in property.Value.EnumerateArray())
                        if (ParseMark(item) is { } mark) marks.Add(mark);
                    break;
                case ParagraphsName when property.Value.ValueKind == JsonValueKind.Array:
                    foreach (var item in property.Value.EnumerateArray())
                        if (ParseParagraph(item) is { } paragraph) paragraphs.Add(paragraph);
                    break;
                case MarksName or ParagraphsName:
                    break; // our own property in an unusable shape: dropped
                default:
                    (extra ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal))[property.Name] = property.Value.Clone();
                    break;
            }
        }

        return new NoteTextFormatting { Version = version, TextHash = hash, Marks = marks, Paragraphs = paragraphs, Extra = extra };
    }

    private static NoteTextMark? ParseMark(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !item.TryGetProperty(KindName, out var kind) || kind.ValueKind != JsonValueKind.String
            || !TryGetInt(item, StartName, out var start) || !TryGetInt(item, LengthName, out var length)
            || start < 0 || length <= 0)
            return null;

        string? url = null, family = null;
        double? points = null;
        Dictionary<string, JsonElement>? extra = null;
        foreach (var property in item.EnumerateObject())
        {
            switch (property.Name)
            {
                case KindName or StartName or LengthName:
                    break;
                case UrlName when property.Value.ValueKind == JsonValueKind.String:
                    url = property.Value.GetString();
                    break;
                case FamilyName when property.Value.ValueKind == JsonValueKind.String:
                    family = property.Value.GetString();
                    break;
                case PointsName when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDouble(out var number):
                    points = number;
                    break;
                default:
                    (extra ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal))[property.Name] = property.Value.Clone();
                    break;
            }
        }

        return new NoteTextMark { Kind = kind.GetString()!, Start = start, Length = length, Url = url, Points = points, Family = family, Extra = extra };
    }

    private static NoteParagraphFormat? ParseParagraph(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !TryGetInt(item, IndexName, out var index) || index < 0) return null;
        string? align = null;
        Dictionary<string, JsonElement>? extra = null;
        foreach (var property in item.EnumerateObject())
        {
            switch (property.Name)
            {
                case IndexName:
                    break;
                case AlignName when property.Value.ValueKind == JsonValueKind.String:
                    align = property.Value.GetString();
                    break;
                default:
                    (extra ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal))[property.Name] = property.Value.Clone();
                    break;
            }
        }

        return new NoteParagraphFormat { Index = index, Align = align, Extra = extra };
    }

    private static bool TryGetInt(JsonElement item, string name, out int value)
    {
        value = 0;
        return item.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value);
    }

    public override void Write(Utf8JsonWriter writer, NoteTextFormatting value, JsonSerializerOptions options)
    {
        if (value.Opaque is { } opaque)
        {
            opaque.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        writer.WriteNumber(VersionName, value.Version);
        if (value.TextHash is { } hash) writer.WriteString(TextHashName, hash);
        writer.WriteStartArray(MarksName);
        foreach (var mark in value.Marks)
        {
            writer.WriteStartObject();
            writer.WriteString(KindName, mark.Kind);
            writer.WriteNumber(StartName, mark.Start);
            writer.WriteNumber(LengthName, mark.Length);
            if (mark.Url is { } url) writer.WriteString(UrlName, url);
            if (mark.Points is { } points) writer.WriteNumber(PointsName, points);
            if (mark.Family is { } family) writer.WriteString(FamilyName, family);
            // A known property kept only in its unusable form (say "points": "large") is written back as it was.
            WriteExtra(writer, mark.Extra, KindName, StartName, LengthName,
                mark.Url is null ? null : UrlName, mark.Points is null ? null : PointsName, mark.Family is null ? null : FamilyName);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (value.Paragraphs.Count > 0)
        {
            writer.WriteStartArray(ParagraphsName);
            foreach (var paragraph in value.Paragraphs)
            {
                writer.WriteStartObject();
                writer.WriteNumber(IndexName, paragraph.Index);
                if (paragraph.Align is { } align) writer.WriteString(AlignName, align);
                WriteExtra(writer, paragraph.Extra, IndexName, paragraph.Align is null ? null : AlignName);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        WriteExtra(writer, value.Extra, VersionName, TextHashName, MarksName, ParagraphsName);
        writer.WriteEndObject();
    }

    private static void WriteExtra(Utf8JsonWriter writer, IReadOnlyDictionary<string, JsonElement>? extra, params string?[] reserved)
    {
        if (extra is null) return;
        foreach (var (name, element) in extra)
        {
            if (Array.IndexOf(reserved, name) >= 0) continue;
            writer.WritePropertyName(name);
            element.WriteTo(writer);
        }
    }
}
