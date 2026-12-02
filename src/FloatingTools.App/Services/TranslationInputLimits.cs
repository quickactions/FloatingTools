namespace FloatingTools.App.Services;

/// <summary>
/// How much text one translation takes. Typed text and captured screen text share one limit:
/// the request scales its output budget with the text (up to captured-paragraph size), so a
/// separate, smaller limit for typed text had no technical reason.
/// </summary>
public static class TranslationInputLimits
{
    public const int MaximumWordCount = 400;

    /// <summary>Characters (long words, code, text without spaces).</summary>
    public const int MaximumLength = 4000;

    public const string MaximumWordCountMessage =
        "Maximum 400 words (4,000 characters) per translation.";

    public static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var count = 0;
        var insideWord = false;
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                insideWord = false;
                continue;
            }

            if (!insideWord)
            {
                count++;
                insideWord = true;
            }
        }

        return count;
    }

    public static bool IsWithinWordLimit(string? text) =>
        (text?.Length ?? 0) <= MaximumLength && CountWords(text) <= MaximumWordCount;
}
