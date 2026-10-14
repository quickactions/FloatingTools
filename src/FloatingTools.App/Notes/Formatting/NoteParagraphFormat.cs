using System.Text.Json;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// A paragraph's visual alignment. <see cref="Auto"/> is no override: the paragraph follows
/// Notes' direction policy (Hebrew starts on the right, English on the left). The others are
/// physical and never change the paragraph's text direction.
/// </summary>
public enum NoteParagraphAlignment
{
    Auto,
    Left,
    Center,
    Right
}

/// <summary>
/// Formatting of one logical paragraph of a text block: a line of its saved text, counted
/// from 0 (lines end at "\r\n", "\n" or "\r"; see <see cref="TextUnits"/>). Persisted as
/// <c>{ "index": 2, "align": "center" }</c>; only paragraphs with something to say are
/// written. An alignment value this build does not know is kept and shown as Auto.
/// </summary>
public sealed record NoteParagraphFormat
{
    public const string LeftValue = "left";
    public const string CenterValue = "center";
    public const string RightValue = "right";

    public int Index { get; init; }
    public string? Align { get; init; }

    /// <summary>Properties this build does not understand, written back unchanged.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Extra { get; init; }

    public NoteParagraphAlignment Alignment => Parse(Align);

    /// <summary>Nothing worth persisting: Auto alignment and no unknown properties.</summary>
    public bool IsDefault => Align is null && Extra is not { Count: > 0 };

    public static NoteParagraphAlignment Parse(string? value) => value switch
    {
        LeftValue => NoteParagraphAlignment.Left,
        CenterValue => NoteParagraphAlignment.Center,
        RightValue => NoteParagraphAlignment.Right,
        _ => NoteParagraphAlignment.Auto
    };

    public static string? Format(NoteParagraphAlignment alignment) => alignment switch
    {
        NoteParagraphAlignment.Left => LeftValue,
        NoteParagraphAlignment.Center => CenterValue,
        NoteParagraphAlignment.Right => RightValue,
        _ => null
    };
}
