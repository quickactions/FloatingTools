using System.Globalization;

namespace FloatingTools.App.Notes.Formatting;

/// <summary>
/// Identifies the exact saved text a block's formatting was written for. Formatting ranges
/// are only meaningful for that text: a build that does not understand formatting can edit
/// <c>Text</c> while keeping the formatting it does not know, and a newer build must then see
/// that the ranges no longer belong to it.
///
/// FNV-1a 64 over the UTF-16 code units of the text (low byte, then high byte), followed by
/// one byte for the inline-math escape flag (escapes change which characters are formulas,
/// and so what a range counts). Written as "fnv1a64:" and 16 lowercase hex digits; the
/// prefix leaves room for another algorithm. It detects edits; it is not a security check.
/// </summary>
public static class TextFingerprint
{
    public const string Prefix = "fnv1a64:";

    private const ulong OffsetBasis = 14695981039346656037;
    private const ulong Prime = 1099511628211;

    public static string Of(string text, bool escapes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hash = OffsetBasis;
        foreach (var character in text)
        {
            hash = (hash ^ (byte)character) * Prime;
            hash = (hash ^ (byte)(character >> 8)) * Prime;
        }

        hash = (hash ^ (escapes ? 1UL : 0UL)) * Prime;
        return Prefix + hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
