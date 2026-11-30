using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Languages;

/// <summary>
/// Where one text goes. <see cref="SourceLanguage"/> is null when only the provider can tell
/// (two languages share a script). <see cref="FallbackTargetLanguage"/>: the provider translates
/// there instead when the text turns out to be in <see cref="TargetLanguage"/> already, so no
/// text is ever "translated" into its own language.
/// </summary>
public sealed record TranslationRoute(
    string? SourceLanguage,
    string TargetLanguage,
    string? FallbackTargetLanguage)
{
    public TranslationDirection ToDirection() =>
        new(SourceLanguage ?? string.Empty, TargetLanguage);
}

/// <summary>An immutable snapshot of the user's languages and the routing rules built on them.</summary>
public sealed record LanguagePreferences(
    string Primary,
    string Secondary,
    string? TranslationTarget = null,
    bool TranslateCapturedText = false,
    bool TranslateWordsOnHover = true)
{
    public static LanguagePreferences Default { get; } = new("he", "en");

    public static LanguagePreferences From(LanguageSettings? settings)
    {
        if (settings is null) return Default;
        var primary = SupportedLanguages.Normalize(settings.Primary) ?? Default.Primary;
        var secondary = SupportedLanguages.Normalize(settings.Secondary)
            ?? (primary == Default.Secondary ? Default.Primary : Default.Secondary);
        if (secondary == primary) secondary = primary == Default.Secondary ? Default.Primary : Default.Secondary;
        return new LanguagePreferences(
            primary,
            secondary,
            SupportedLanguages.Normalize(settings.TranslationTarget),
            settings.TranslateCapturedText,
            settings.TranslateWordsOnHover);
    }

    public void WriteTo(LanguageSettings settings)
    {
        settings.Primary = Primary;
        settings.Secondary = Secondary;
        settings.TranslationTarget = TranslationTarget;
        settings.TranslateCapturedText = TranslateCapturedText;
        settings.TranslateWordsOnHover = TranslateWordsOnHover;
    }

    public LanguageInfo PrimaryLanguage => SupportedLanguages.Find(Primary)!;

    public LanguageInfo SecondaryLanguage => SupportedLanguages.Find(Secondary)!;

    /// <summary>The language a text is in, when its script alone says so (null for Latin among several Latin languages…).</summary>
    public string? DetectLanguage(ScriptProfile profile)
    {
        var script = profile.Dominant;
        if (script == WritingScript.Unknown) return null;
        // The user's own languages first: Cyrillic for someone who set Ukrainian is Ukrainian.
        foreach (var language in new[] { PrimaryLanguage, SecondaryLanguage })
        {
            if (language.Script == script
                && (PrimaryLanguage.Script != SecondaryLanguage.Script || language.HasDistinctScript))
                return language.Code;
        }

        var candidates = SupportedLanguages.All.Where(language => language.Script == script).ToArray();
        return candidates.Length == 1 ? candidates[0].Code : null;
    }

    /// <summary>
    /// The route for <paramref name="text"/> in the Translation tool (and captured text):
    /// the explicit target when one is set, otherwise between my language and my second
    /// language. Text in neither goes into my language.
    /// </summary>
    public TranslationRoute ResolveTranslation(string text, bool useExplicitTarget = true)
    {
        var profile = ScriptDetector.Profile(text);
        var detected = DetectLanguage(profile);
        if (useExplicitTarget && TranslationTarget is { } target)
        {
            var fallback = target == Primary ? Secondary : Primary;
            if (detected == target) return new TranslationRoute(detected, fallback, null);
            // Same script as the target but unknown language (English target, French text):
            // the provider decides, and never returns the text in its own language.
            return new TranslationRoute(detected, target, SameScript(target, profile) ? fallback : null);
        }

        if (detected == Primary) return new TranslationRoute(Primary, Secondary, null);
        if (detected == Secondary) return new TranslationRoute(Secondary, Primary, null);
        if (detected is not null) return new TranslationRoute(detected, Primary, null);

        // Script shared by my two languages (English and French) or by several supported ones:
        // into my language, unless it already is.
        return new TranslationRoute(null, Primary, SameScript(Primary, profile) ? Secondary : null);
    }

    /// <summary>
    /// Notes AI Translate: between the two languages only, and only when the text clearly is in
    /// one of them (null: the user chooses).
    /// </summary>
    public string? ResolvePairTarget(string text)
    {
        var profile = ScriptDetector.Profile(text, skipFormulas: true);
        if (profile.Total == 0 || profile.IsMixed) return null;
        var detected = DetectLanguage(profile);
        if (detected == Primary) return Secondary;
        if (detected == Secondary) return Primary;
        if (detected is not null) return Primary;
        // A script neither of my languages uses (Cyrillic for he/en, whether Russian or
        // Ukrainian) is a third language: into my language.
        var dominant = profile.Dominant;
        return dominant != PrimaryLanguage.Script && dominant != SecondaryLanguage.Script ? Primary : null;
    }

    /// <summary>The script whose words the hover and double-click lookups offer: words not in my language.</summary>
    public WritingScript LookupScript =>
        SecondaryLanguage.Script != PrimaryLanguage.Script ? SecondaryLanguage.Script : PrimaryLanguage.Script;

    /// <summary>The route for one word (hover, double-click): into my language, or my second language when it already is.</summary>
    public TranslationRoute ResolveWord(string word)
    {
        var detected = DetectLanguage(ScriptDetector.Profile(word));
        if (detected == Primary) return new TranslationRoute(Primary, Secondary, null);
        return new TranslationRoute(detected, Primary, detected is null ? Secondary : null);
    }

    private static bool SameScript(string code, ScriptProfile profile) =>
        SupportedLanguages.Find(code)?.Script == profile.Dominant;
}
