using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FloatingTools.App.Services;

/// <summary>
/// Cleans recognized text without destroying recognized content. The policy is Unicode-aware
/// rather than an allow-list: every letter, mark, number, punctuation mark, mathematical
/// operator, currency sign and modifier symbol is content (so code, paths, formulas,
/// temperatures and prices survive). Only symbols that the Latin recognizer emits for
/// screen decoration — pictographs and emoji, box drawing, geometric shapes, dingbats,
/// control and private-use characters — are recognition noise, plus a few characters
/// judged by their context (a cent sign that is not attached to a number, a lone "|"
/// standing for the word "I" in capital-letter prose).
/// </summary>
/// <remarks>
/// Character confidence is deliberately not used to remove characters: measured on rendered
/// code, legitimate quotes and pipes scored 0.29–0.63 while clear letters scored 1.0, so a
/// threshold would delete exactly the technical content this policy protects.
/// </remarks>
public static class OcrTextNormalizer
{
    private static readonly Regex InlineWhitespacePattern = new(
        @"[^\S\n]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Normalizes recognized text that has no layout information: visual line breaks inside a
    /// paragraph become spaces (wrapped prose reads as one sentence), lines that look like code
    /// or other structured text keep their line breaks, and blank lines stay paragraph breaks.
    /// </summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var lines = text.ReplaceLineEndings("\n")
            .Split('\n')
            .Select(line => new OcrComposedLine(CleanLine(line), Indent: 0, ParagraphBreakBefore: false))
            .ToList();
        return Compose(MarkBlankLineParagraphs(lines));
    }

    /// <summary>The character policy for one recognized line (no line breaks inside).</summary>
    public static string CleanLine(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return string.Empty;
        }

        var runes = line.EnumerateRunes().ToArray();
        var cleaned = new StringBuilder(line.Length);
        for (var index = 0; index < runes.Length; index++)
        {
            var rune = runes[index];
            if (rune.Value is '\n' or '\r' or '\t' || Rune.IsWhiteSpace(rune))
            {
                cleaned.Append(' ');
                continue;
            }

            switch (Classify(rune))
            {
                case RuneKind.Content:
                    cleaned.Append(rune);
                    break;
                case RuneKind.NumberAttached:
                    // ¢ and ¤ are recognized for icons and bullets far more often than as
                    // currency; keep them only where they belong to a number (50¢).
                    if (IsDigitAt(runes, index - 1) || IsDigitAt(runes, index + 1)) cleaned.Append(rune);
                    else cleaned.Append(' ');
                    break;
                default:
                    cleaned.Append(' ');
                    break;
            }
        }

        var result = InlineWhitespacePattern.Replace(cleaned.ToString(), " ").Trim();
        return RepairStandalonePipes(RepairDrivePaths(result));
    }

    /// <summary>
    /// Builds the final text from recognized lines in reading order. Consecutive prose lines of
    /// one paragraph are joined with a space; structured lines (code, paths, lists, formulas)
    /// keep their line breaks and indentation; paragraph breaks become one blank line.
    /// </summary>
    internal static string Compose(IReadOnlyList<OcrComposedLine> lines)
    {
        var output = new StringBuilder();
        string? previous = null;
        var previousStructured = false;
        foreach (var line in lines)
        {
            if (line.Text.Length == 0)
            {
                continue;
            }

            // An indented line continues the code block above it ("    return x").
            var structured = LooksStructured(line.Text)
                || (line.Indent > 0 && previousStructured && !line.ParagraphBreakBefore);
            if (previous is null)
            {
                // First line of the text.
            }
            else if (line.ParagraphBreakBefore)
            {
                output.Append("\n\n");
            }
            else if (structured || previousStructured)
            {
                output.Append('\n');
            }
            else
            {
                output.Append(' ');
            }

            if (structured && line.Indent > 0)
            {
                output.Append(' ', line.Indent);
            }

            output.Append(line.Text);
            previous = line.Text;
            previousStructured = structured;
        }

        return output.ToString();
    }

    /// <summary>
    /// A line whose line break carries meaning: source code, a file path, a formula or a list
    /// item. Plain prose (including a sentence with a time like 12:30) is not structured.
    /// </summary>
    internal static bool LooksStructured(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return false;
        if (text.EndsWith('{') || text.EndsWith('}') || text.EndsWith(';')) return true;
        if (text.EndsWith(':') && text.Contains('(')) return true; // def f(x):
        if (text.StartsWith("//", StringComparison.Ordinal) || text.StartsWith('#')) return true;
        if (StructuredTokens.Any(token => text.Contains(token, StringComparison.Ordinal))) return true;
        if (PathPattern.IsMatch(text)) return true;
        if (ListItemPattern.IsMatch(text)) return true;
        if (CallPattern.IsMatch(text)) return true;
        return false;
    }

    private static readonly string[] StructuredTokens =
    [
        " = ", "==", "!=", "<=", ">=", "=>", "->", "&&", "||", "::", "**", "+=", "-=", "):", "();",
        "≤", "≥", "≠", "≈", "∑", "∫", "√", "→", "⇒", "⇔"
    ];

    private static readonly Regex PathPattern = new(
        @"(^|\s)([A-Za-z]:\\|\\\\|~/|\./|/[\w.-]+/)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ListItemPattern = new(
        @"^([•‣◦▪\-–*]|\d{1,3}[.)])\s",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // A whole line that is one call or statement: print(total), s.Split('|')
    private static readonly Regex CallPattern = new(
        @"^[A-Za-z_][\w.]*\(.*\)[;,]?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // "C: \Users" — the recognizer often inserts a space after a drive colon.
    private static readonly Regex DrivePathPattern = new(
        @"\b([A-Za-z]): \\(?=\S)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string RepairDrivePaths(string text) =>
        text.Contains(": \\", StringComparison.Ordinal) ? DrivePathPattern.Replace(text, "$1:\\") : text;

    /// <summary>
    /// In capital-letter prose (comics, headings) a lone "|" between two capital words is the
    /// word "I" read as a bar. Everywhere else a pipe is kept: code, shell pipelines, tables
    /// and |x| all use it.
    /// </summary>
    private static string RepairStandalonePipes(string text)
    {
        if (!text.Contains(" | ", StringComparison.Ordinal) && !text.StartsWith("| ", StringComparison.Ordinal))
        {
            return text;
        }

        var tokens = text.Split(' ');
        for (var index = 0; index < tokens.Length; index++)
        {
            if (tokens[index] != "|") continue;
            var before = index > 0 ? tokens[index - 1] : null;
            var after = index + 1 < tokens.Length ? tokens[index + 1] : null;
            if (after is not null && IsCapitalWord(after) && (before is null || IsCapitalWord(before)))
            {
                tokens[index] = "I";
            }
        }

        return string.Join(' ', tokens);
    }

    private static bool IsCapitalWord(string token)
    {
        var letters = 0;
        foreach (var character in token)
        {
            if (char.IsLetter(character))
            {
                if (!char.IsUpper(character)) return false;
                letters++;
            }
            else if (!char.IsPunctuation(character))
            {
                return false;
            }
        }

        return letters > 0;
    }

    private static IReadOnlyList<OcrComposedLine> MarkBlankLineParagraphs(List<OcrComposedLine> lines)
    {
        var result = new List<OcrComposedLine>(lines.Count);
        var pendingBreak = false;
        foreach (var line in lines)
        {
            if (line.Text.Length == 0)
            {
                pendingBreak = result.Count > 0;
                continue;
            }

            result.Add(line with { ParagraphBreakBefore = pendingBreak });
            pendingBreak = false;
        }

        return result;
    }

    private static bool IsDigitAt(Rune[] runes, int index) =>
        index >= 0 && index < runes.Length && Rune.IsDigit(runes[index]);

    private enum RuneKind
    {
        Content,
        NumberAttached,
        Noise
    }

    private static RuneKind Classify(Rune rune)
    {
        var value = rune.Value;
        if (value is 0xA2 or 0xA4) return RuneKind.NumberAttached; // ¢ ¤
        if (value is 0xA6 or 0xFFFD) return RuneKind.Noise; // ¦, replacement character

        var category = Rune.GetUnicodeCategory(rune);
        switch (category)
        {
            case UnicodeCategory.UppercaseLetter:
            case UnicodeCategory.LowercaseLetter:
            case UnicodeCategory.TitlecaseLetter:
            case UnicodeCategory.ModifierLetter:
            case UnicodeCategory.OtherLetter:
            case UnicodeCategory.NonSpacingMark:
            case UnicodeCategory.SpacingCombiningMark:
            case UnicodeCategory.EnclosingMark:
            case UnicodeCategory.DecimalDigitNumber:
            case UnicodeCategory.LetterNumber:
            case UnicodeCategory.OtherNumber:
            case UnicodeCategory.ConnectorPunctuation:
            case UnicodeCategory.DashPunctuation:
            case UnicodeCategory.OpenPunctuation:
            case UnicodeCategory.ClosePunctuation:
            case UnicodeCategory.InitialQuotePunctuation:
            case UnicodeCategory.FinalQuotePunctuation:
            case UnicodeCategory.OtherPunctuation:
            case UnicodeCategory.MathSymbol:
            case UnicodeCategory.CurrencySymbol:
            case UnicodeCategory.ModifierSymbol:
                return RuneKind.Content;
            case UnicodeCategory.OtherSymbol:
                return IsTechnicalSymbol(value) ? RuneKind.Content : RuneKind.Noise;
            default:
                // Controls, format characters, surrogates, private use, unassigned.
                return RuneKind.Noise;
        }
    }

    /// <summary>"Other symbols" that are notation rather than decoration.</summary>
    private static bool IsTechnicalSymbol(int value) =>
        value is 0xB0 or 0xA9 or 0xAE // ° © ®
        || value is >= 0x2100 and <= 0x214F // letterlike: ℃ ℉ № ™ Ω ℮ …
        || value is >= 0x2190 and <= 0x21FF // arrows
        || value is >= 0x2300 and <= 0x23FF // technical: ⌀ ⌘ ⏨ …
        || value is >= 0x27F0 and <= 0x27FF // supplemental arrows A
        || value is >= 0x2900 and <= 0x297F // supplemental arrows B
        || value is >= 0x2B00 and <= 0x2B0D; // ⬀–⬍ arrows
}

/// <summary>One recognized line in reading order, ready to be composed into text.</summary>
/// <param name="Indent">Leading spaces the line had on screen (structured text only).</param>
internal readonly record struct OcrComposedLine(string Text, int Indent, bool ParagraphBreakBefore);
