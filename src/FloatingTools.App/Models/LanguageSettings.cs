namespace FloatingTools.App.Models;

/// <summary>
/// The user's languages, shared by Translation, captured-text translation, word hover and
/// Notes AI Translate. Separate from the interface language (<see cref="AppSettings.ApplicationLanguage"/>).
/// Codes are ISO 639-1 from <c>SupportedLanguages</c>.
/// </summary>
public sealed class LanguageSettings
{
    /// <summary>"My language": what translations go into by default.</summary>
    public string Primary { get; set; } = "he";

    /// <summary>"Second language": where text already in my language goes.</summary>
    public string Secondary { get; set; } = "en";

    /// <summary>The Translation tool's explicit target; null = automatic between the two languages.</summary>
    public string? TranslationTarget { get; set; }

    /// <summary>Captured screen text is sent for translation right away. Off by default: sending is explicit.</summary>
    public bool TranslateCapturedText { get; set; }

    /// <summary>Resting the pointer on a word in a translation shows that word's meaning.</summary>
    public bool TranslateWordsOnHover { get; set; } = true;

    /// <summary>The first language settings for someone who only had the old he/en mode.</summary>
    public static LanguageSettings FromLegacy(TranslationLanguageMode mode) => new()
    {
        Primary = "he",
        Secondary = "en",
        TranslationTarget = mode switch
        {
            TranslationLanguageMode.HebrewToEnglish => "en",
            TranslationLanguageMode.EnglishToHebrew => "he",
            _ => null
        }
    };

    /// <summary>The closest old mode, written alongside so an older build reads the same direction.</summary>
    public TranslationLanguageMode ToLegacyMode()
    {
        var pair = (Primary, Secondary) is ("he", "en") or ("en", "he");
        return pair switch
        {
            true when TranslationTarget == "en" => TranslationLanguageMode.HebrewToEnglish,
            true when TranslationTarget == "he" => TranslationLanguageMode.EnglishToHebrew,
            _ => TranslationLanguageMode.Automatic
        };
    }

    public LanguageSettings Clone() => (LanguageSettings)MemberwiseClone();
}
