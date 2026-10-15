using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FloatingTools.App.Services;

/// <summary>
/// Turns visible text into a note title: its first meaningful line (never a later line to fill
/// a word count), whitespace collapsed, at most <see cref="MaximumTitleLength"/> characters cut
/// at a word boundary (marked "…"), ordinary trailing punctuation removed. A line with only
/// whitespace or punctuation is not meaningful.
/// </summary>
public static partial class NoteTitleGenerator
{
    public const string UntitledTitle = "Untitled note";

    /// <summary>A note whose only content is images without titles.</summary>
    public const string ImageNoteTitle = "Image note";

    /// <summary>Longest automatic title, in characters (the "…" included).</summary>
    public const int MaximumTitleLength = 60;

    /// <summary>Longest title the user may give a note.</summary>
    public const int MaximumManualTitleLength = 80;

    /// <summary>The title of <paramref name="content"/>'s first meaningful line, or <see cref="UntitledTitle"/>.</summary>
    public static string Generate(string? content) => FromText(content) ?? UntitledTitle;

    /// <summary>The title of the first meaningful line of <paramref name="text"/>; null when it has none.</summary>
    public static string? FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (FromLine(line) is { } title) return title;
        }

        return null;
    }

    /// <summary>One line as a title; null when it is not meaningful.</summary>
    public static string? FromLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var text = Whitespace().Replace(line.Trim(), " ");
        var cut = false;
        if (text.Length > MaximumTitleLength)
        {
            // At the last word boundary that keeps a useful title; one very long word is cut.
            var room = MaximumTitleLength - 1;
            var boundary = text.LastIndexOf(' ', room);
            var end = boundary >= room / 2 ? boundary : room;
            if (char.IsHighSurrogate(text[end - 1])) end--; // never half an emoji
            text = text[..end];
            cut = true;
        }

        text = TrimTrailingPunctuation(text.TrimEnd());
        if (text.Length == 0) return null;
        return cut ? text + "…" : text;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private static string TrimTrailingPunctuation(string title)
    {
        var end = title.Length;
        while (end > 0
               && Rune.DecodeLastFromUtf16(title.AsSpan(0, end), out var rune, out var consumed)
                   == OperationStatus.Done
               && (Rune.IsWhiteSpace(rune) || IsRemovableTrailingPunctuation(rune)))
        {
            end -= consumed;
        }

        return title[..end];
    }

    private static bool IsRemovableTrailingPunctuation(Rune rune)
    {
        if (rune.Value is '׳' or '״' or '\'' or '"'
            or '#' or '%' or '@' or '&' or '*' or '/')
        {
            return false;
        }

        return Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.ConnectorPunctuation or
            UnicodeCategory.DashPunctuation or
            UnicodeCategory.OtherPunctuation;
    }
}
