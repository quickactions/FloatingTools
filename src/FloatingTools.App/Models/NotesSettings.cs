using System.Text.Json;
using System.Text.Json.Serialization;
using FloatingTools.App.Notes.Formatting;

namespace FloatingTools.App.Models;

/// <summary>
/// N7: the Notes formatting defaults, an application preference (settings.json, never
/// notes.json). Each value is read leniently: one unusable value falls back on its own
/// (see <see cref="NoteTextDefaults.Normalize"/>) instead of resetting every setting.
/// </summary>
public sealed class NotesSettings
{
    [JsonConverter(typeof(LenientStringJsonConverter))]
    public string? DefaultFontFamily { get; set; } = NoteTextDefaults.BuiltInFontFamily;

    [JsonConverter(typeof(LenientNumberJsonConverter))]
    public double? DefaultFontSize { get; set; } = NoteTextDefaults.BuiltInPoints;

    [JsonConverter(typeof(LenientAlignmentJsonConverter))]
    public NoteParagraphAlignment DefaultAlignment { get; set; } = NoteParagraphAlignment.Auto;

    public NoteTextDefaults ToDefaults() => NoteTextDefaults.Normalize(DefaultFontFamily, DefaultFontSize, DefaultAlignment);

    public void Set(NoteTextDefaults defaults)
    {
        DefaultFontFamily = defaults.FontFamily;
        DefaultFontSize = defaults.Points;
        DefaultAlignment = defaults.Alignment;
    }

    private static void Skip(ref Utf8JsonReader reader)
    {
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
    }

    internal sealed class LenientStringJsonConverter : JsonConverter<string?>
    {
        public override bool HandleNull => true;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return reader.GetString();
            Skip(ref reader);
            return null;
        }

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    internal sealed class LenientNumberJsonConverter : JsonConverter<double?>
    {
        public override bool HandleNull => true;

        public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var number)) return number;
            if (reader.TokenType == JsonTokenType.String
                && double.TryParse(reader.GetString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
            Skip(ref reader);
            return null;
        }

        public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
        {
            if (value is { } number && double.IsFinite(number)) writer.WriteNumberValue(number);
            else writer.WriteNullValue();
        }
    }

    internal sealed class LenientAlignmentJsonConverter : JsonConverter<NoteParagraphAlignment>
    {
        public override NoteParagraphAlignment Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String
                && Enum.TryParse<NoteParagraphAlignment>(reader.GetString(), ignoreCase: true, out var parsed)
                && Enum.IsDefined(parsed)) return parsed;
            Skip(ref reader);
            return NoteParagraphAlignment.Auto;
        }

        public override void Write(Utf8JsonWriter writer, NoteParagraphAlignment value, JsonSerializerOptions options) =>
            writer.WriteStringValue((Enum.IsDefined(value) ? value : NoteParagraphAlignment.Auto).ToString());
    }
}
