using System.Globalization;
using System.Text;
using FloatingTools.App.Services.Languages;

namespace FloatingTools.App.Services;

/// <summary>
/// The word at a character index for scripts other than Latin (Hebrew, Arabic, Cyrillic,
/// Greek…): letters of that script with their marks (niqqud, harakat), joined inside by an
/// apostrophe, geresh, gershayim or hyphen. Scripts written without spaces (Chinese,
/// Japanese, Thai) have no word boundaries here and are never offered.
/// </summary>
public static class WordSelectionHelper
{
    public static bool TryExtract(string? text, int characterIndex, WritingScript script, out EnglishWordSelection selection)
    {
        selection = default;
        if (script is WritingScript.Unknown or WritingScript.Han or WritingScript.Kana or WritingScript.Thai)
            return false;
        if (script == WritingScript.Latin)
            return EnglishWordSelectionHelper.TryExtract(text, characterIndex, out selection);
        if (string.IsNullOrEmpty(text) || characterIndex < 0 || characterIndex >= text.Length)
            return false;
        if (!IsWordCharacter(text, characterIndex, script)) return false;

        var start = characterIndex;
        while (start > 0 && IsWordCharacter(text, start - 1, script)) start--;
        var end = characterIndex + 1;
        while (end < text.Length && IsWordCharacter(text, end, script)) end++;

        // Joiners and marks never begin or end a word.
        while (start < end && !IsLetterOf(text, start, script)) start++;
        while (end > start && !IsLetterOf(text, end - 1, script)) end--;
        if (start >= end) return false;
        // Part of a longer token in another script or with digits (an identifier): not a word.
        if (start > 0 && (char.IsLetterOrDigit(text[start - 1]) && !char.IsWhiteSpace(text[start - 1]))) return false;
        if (end < text.Length && char.IsLetterOrDigit(text[end])) return false;

        selection = new EnglishWordSelection(start, end - start, text[start..end]);
        return true;
    }

    private static bool IsWordCharacter(string text, int index, WritingScript script)
    {
        var character = text[index];
        if (character is '\'' or '’' or '׳' or '״' or '-') return true;
        if (char.IsSurrogate(character)) return false;
        var category = char.GetUnicodeCategory(character);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            return index > 0 && IsWordCharacter(text, index - 1, script);
        return IsLetterOf(text, index, script);
    }

    private static bool IsLetterOf(string text, int index, WritingScript script)
    {
        var character = text[index];
        return !char.IsSurrogate(character)
            && char.IsLetter(character)
            && ScriptDetector.Classify(new Rune(character)) == script;
    }
}
