using System.Text;
using System.Text.RegularExpressions;

namespace FloatingTools.App.Services;

/// <summary>
/// Decides whether a recognition result is text at all, or only stray marks (a lone digit, a
/// bar, an asterisk) that the detector found in decoration. It never changes the text.
/// </summary>
public static class OcrTextValidator
{
    private static readonly Regex SingleLetterWordPattern = new(
        @"(^|[^\p{L}\p{N}])(I|A|a)([^\p{L}\p{N}]|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// True when the text holds at least two letters or digits in any script (a word, a number
    /// such as 12, an expression such as x = 5), or the one-letter words I and A.
    /// </summary>
    public static bool ContainsMeaningfulText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var alphanumeric = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune) && ++alphanumeric >= 2)
            {
                return true;
            }
        }

        return SingleLetterWordPattern.IsMatch(text);
    }
}
