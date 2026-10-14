using System.Text.Json;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>What a mark does, as this build understands it.</summary>
public enum NoteMarkKind
{
    Bold,
    Italic,
    Link,
    FontSize,
    FontFamily,

    /// <summary>
    /// A kind this build does not know, or a known kind whose value it cannot use (a link
    /// to an unsupported scheme, a font size that is not a number). Kept, moved with the
    /// text it covers, written back; never shown and never applied to new text.
    /// </summary>
    Unknown
}

/// <summary>
/// One character-formatting range of a text block. <see cref="Start"/> and
/// <see cref="Length"/> count the block's content units (see <see cref="TextUnits"/>): each
/// prose UTF-16 code unit is one, each inline formula is one. A mark never splits a formula,
/// and different kinds may overlap. Values are semantic (points, a family name, a URL), never
/// presentation types.
///
/// Persisted as <c>{ "kind": "bold", "start": 0, "length": 5 }</c>, with <c>"url"</c>,
/// <c>"points"</c> or <c>"family"</c> for the valued kinds. Properties this build does not
/// understand travel with the mark in <see cref="Extra"/>.
/// </summary>
public sealed record NoteTextMark
{
    public const string BoldKind = "bold";
    public const string ItalicKind = "italic";
    public const string LinkKind = "link";
    public const string FontSizeKind = "fontSize";
    public const string FontFamilyKind = "fontFamily";

    public required string Kind { get; init; }
    public int Start { get; init; }
    public int Length { get; init; }
    public string? Url { get; init; }
    public double? Points { get; init; }
    public string? Family { get; init; }

    /// <summary>Properties this build does not understand, written back unchanged.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Extra { get; init; }

    public int End => Start + Length;

    public NoteMarkKind Type => Kind switch
    {
        BoldKind => NoteMarkKind.Bold,
        ItalicKind => NoteMarkKind.Italic,
        LinkKind when Url is not null && NoteLinkPolicy.IsSupported(Url) => NoteMarkKind.Link,
        FontSizeKind when Points is { } points && NoteFontSizes.IsUsable(points) => NoteMarkKind.FontSize,
        FontFamilyKind when Family is not null && NoteFontFamilies.IsValidName(Family) => NoteMarkKind.FontFamily,
        _ => NoteMarkKind.Unknown
    };

    public static NoteTextMark Bold(int start, int length) => new() { Kind = BoldKind, Start = start, Length = length };
    public static NoteTextMark Italic(int start, int length) => new() { Kind = ItalicKind, Start = start, Length = length };
    public static NoteTextMark Link(int start, int length, string url) => new() { Kind = LinkKind, Start = start, Length = length, Url = url };
    public static NoteTextMark FontSize(int start, int length, double points) => new() { Kind = FontSizeKind, Start = start, Length = length, Points = points };
    public static NoteTextMark FontFamily(int start, int length, string family) => new() { Kind = FontFamilyKind, Start = start, Length = length, Family = family };
}

/// <summary>
/// The persisted font size unit is the typographic point (1/72 inch): what Word and PDF use
/// and what a size picker shows, independent of screen DPI and of the panel zoom. The editor
/// draws a point as 96/72 device-independent pixels. Values outside the safe range are
/// clamped, so a damaged note can never ask for an absurd layout size.
/// </summary>
public static class NoteFontSizes
{
    public const double MinimumPoints = 6;
    public const double MaximumPoints = 72;
    public const double DipsPerPoint = 96d / 72d;

    /// <summary>A positive, finite number: usable once clamped.</summary>
    public static bool IsUsable(double points) => double.IsFinite(points) && points > 0;

    /// <summary>Clamped into the safe range and rounded to half points.</summary>
    public static double Normalize(double points) =>
        Math.Round(Math.Clamp(points, MinimumPoints, MaximumPoints) * 2, MidpointRounding.AwayFromZero) / 2;

    public static double ToDips(double points) => Normalize(points) * DipsPerPoint;
}

/// <summary>
/// A font family is persisted as its name (for example "Georgia"). Only plain names are
/// accepted: never a fallback list, a path or a URI, so a note can never make WPF load a
/// font file. A family that is not installed simply falls back to the editor's font.
/// </summary>
public static class NoteFontFamilies
{
    public const int MaximumNameLength = 64;

    public static bool IsValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaximumNameLength || name != name.Trim()) return false;
        foreach (var character in name)
        {
            if (char.IsControl(character) || character is ',' or ';' or '#' or '/' or '\\' or ':' or '"' or '<' or '>' or '|' or '?' or '*')
                return false;
        }

        return true;
    }

    /// <summary>The name trimmed, or null when it cannot be used.</summary>
    public static string? Normalize(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed is not null && IsValidName(trimmed) ? trimmed : null;
    }
}

/// <summary>Inline links in text: absolute http and https URLs only.</summary>
public static class NoteLinkPolicy
{
    public const int MaximumLength = 2048;

    public static bool IsSupported(string url) => Normalize(url) is not null && url == url.Trim();

    /// <summary>The URL trimmed, or null when it is not a supported absolute http(s) URL.</summary>
    public static string? Normalize(string? url)
    {
        var trimmed = url?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaximumLength) return null;
        foreach (var character in trimmed)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character)) return null;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && !string.IsNullOrEmpty(uri.Host)
            ? trimmed
            : null;
    }
}
