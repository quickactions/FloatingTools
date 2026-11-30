using System.Globalization;
using System.Text;

namespace FloatingTools.App.Services.Languages;

/// <summary>
/// Words per script in a text. Words, not letters, so a long English identifier does not
/// outweigh a Hebrew sentence; technical tokens (paths, file names, addresses, code with
/// digits or underscores) are not counted as Latin words at all.
/// </summary>
public sealed record ScriptProfile(IReadOnlyDictionary<WritingScript, int> Words)
{
    public int Total => Words.Values.Sum();

    public int this[WritingScript script] => Words.TryGetValue(script, out var count) ? count : 0;

    /// <summary>
    /// The script most words are in. Japanese counts as Kana as soon as kana appear (its
    /// sentences mix kana and kanji). Unknown when there are no words.
    /// </summary>
    public WritingScript Dominant
    {
        get
        {
            if (Total == 0) return WritingScript.Unknown;
            if (this[WritingScript.Kana] > 0) return WritingScript.Kana;
            return Words.OrderByDescending(pair => pair.Value)
                // A tie goes to the non-Latin script: a Hebrew sentence with an English term is Hebrew.
                .ThenBy(pair => pair.Key == WritingScript.Latin ? 1 : 0)
                .First().Key;
        }
    }

    /// <summary>The dominant script holds less than three quarters of the words.</summary>
    public bool IsMixed
    {
        get
        {
            var dominant = Dominant;
            if (dominant == WritingScript.Unknown) return false;
            var share = dominant == WritingScript.Kana
                ? this[WritingScript.Kana] + this[WritingScript.Han]
                : this[dominant];
            return share * 4 < Total * 3;
        }
    }
}

/// <summary>Which writing system a text is in, from its letters alone (no provider call).</summary>
public static class ScriptDetector
{
    /// <param name="skipFormulas">Notes text: words inside <c>$latex$</c> say nothing about the prose.</param>
    public static ScriptProfile Profile(string? text, bool skipFormulas = false)
    {
        var counts = new Dictionary<WritingScript, int>();
        if (string.IsNullOrEmpty(text)) return new ScriptProfile(counts);
        if (skipFormulas) text = WithoutFormulas(text);
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var technical = IsTechnical(token);
            var previous = WritingScript.Unknown;
            foreach (var rune in token.EnumerateRunes())
            {
                if (!Rune.IsLetter(rune))
                {
                    // Marks (niqqud, accents) and joiners continue a word; anything else ends it.
                    if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                        && rune.Value is not ('\'' or '’' or '׳' or '״' or '-'))
                        previous = WritingScript.Unknown;
                    continue;
                }

                var script = Classify(rune);
                if (script == previous) continue;
                previous = script;
                if (script == WritingScript.Unknown || (technical && script == WritingScript.Latin)) continue;
                counts[script] = counts.TryGetValue(script, out var count) ? count + 1 : 1;
            }
        }

        return new ScriptProfile(counts);
    }

    public static WritingScript Dominant(string? text) => Profile(text).Dominant;

    /// <summary>Paths, file names, addresses and identifiers: Latin letters in them are not prose.</summary>
    private static bool IsTechnical(string token)
    {
        var trimmed = token.Trim('(', ')', '[', ']', '{', '}', '"', '\'', ',', ';', '!', '?', '“', '”');
        if (trimmed.EndsWith('.') || trimmed.EndsWith(':')) trimmed = trimmed[..^1];
        foreach (var character in trimmed)
        {
            if (char.IsAsciiDigit(character) || character is '\\' or '/' or '_' or '@' or '.' or ':' or '=' or '<' or '>' or '#')
                return true;
        }

        return false;
    }

    private static string WithoutFormulas(string text)
    {
        // Only balanced pairs are formulas; an odd "$" is a currency sign.
        if (text.Count(character => character == '$') < 2) return text;
        var builder = new StringBuilder(text.Length);
        var inFormula = false;
        var lastDollar = text.LastIndexOf('$');
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '$' && (inFormula || index < lastDollar))
            {
                inFormula = !inFormula;
                builder.Append(' ');
                continue;
            }

            builder.Append(inFormula ? ' ' : character);
        }

        return builder.ToString();
    }

    public static WritingScript Classify(Rune rune)
    {
        var value = rune.Value;
        return value switch
        {
            <= 0x02AF => WritingScript.Latin,
            >= 0x1E00 and <= 0x1EFF => WritingScript.Latin,
            >= 0xFF21 and <= 0xFF5A => WritingScript.Latin,
            >= 0x0370 and <= 0x03FF or >= 0x1F00 and <= 0x1FFF => WritingScript.Greek,
            >= 0x0400 and <= 0x052F => WritingScript.Cyrillic,
            >= 0x0590 and <= 0x05FF or >= 0xFB1D and <= 0xFB4F => WritingScript.Hebrew,
            >= 0x0600 and <= 0x06FF or >= 0x0750 and <= 0x077F or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF
                => WritingScript.Arabic,
            >= 0x0900 and <= 0x097F => WritingScript.Devanagari,
            >= 0x0E00 and <= 0x0E7F => WritingScript.Thai,
            >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9F => WritingScript.Kana,
            >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F => WritingScript.Hangul,
            >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF or >= 0x20000 and <= 0x2FFFF => WritingScript.Han,
            _ => WritingScript.Unknown
        };
    }
}
