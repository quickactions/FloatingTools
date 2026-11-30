namespace FloatingTools.App.Services.Languages;

/// <summary>The writing systems the local detector tells apart.</summary>
public enum WritingScript
{
    Unknown,
    Latin,
    Hebrew,
    Arabic,
    Cyrillic,
    Greek,
    Han,
    Kana,
    Hangul,
    Devanagari,
    Thai
}

/// <param name="Code">ISO 639-1 code sent to the provider.</param>
/// <param name="EnglishName">The name used in provider instructions.</param>
/// <param name="NativeName">The name shown to the user.</param>
public sealed record LanguageInfo(
    string Code,
    string EnglishName,
    string NativeName,
    WritingScript Script,
    bool IsRightToLeft = false)
{
    /// <summary>A script only this language uses among the supported ones (Hebrew, Greek…), so text in it is this language.</summary>
    public bool HasDistinctScript => SupportedLanguages.All.Count(other => other.Script == Script) == 1;
}

/// <summary>The languages FloatingTools offers for translation (the provider handles each well).</summary>
public static class SupportedLanguages
{
    public static IReadOnlyList<LanguageInfo> All { get; } =
    [
        new("he", "Hebrew", "עברית", WritingScript.Hebrew, IsRightToLeft: true),
        new("en", "English", "English", WritingScript.Latin),
        new("ar", "Arabic", "العربية", WritingScript.Arabic, IsRightToLeft: true),
        new("ru", "Russian", "Русский", WritingScript.Cyrillic),
        new("uk", "Ukrainian", "Українська", WritingScript.Cyrillic),
        new("fr", "French", "Français", WritingScript.Latin),
        new("es", "Spanish", "Español", WritingScript.Latin),
        new("de", "German", "Deutsch", WritingScript.Latin),
        new("it", "Italian", "Italiano", WritingScript.Latin),
        new("pt", "Portuguese", "Português", WritingScript.Latin),
        new("nl", "Dutch", "Nederlands", WritingScript.Latin),
        new("pl", "Polish", "Polski", WritingScript.Latin),
        new("tr", "Turkish", "Türkçe", WritingScript.Latin),
        new("el", "Greek", "Ελληνικά", WritingScript.Greek),
        new("zh", "Chinese (Simplified)", "中文（简体）", WritingScript.Han),
        new("ja", "Japanese", "日本語", WritingScript.Kana),
        new("ko", "Korean", "한국어", WritingScript.Hangul),
        new("hi", "Hindi", "हिन्दी", WritingScript.Devanagari),
        new("th", "Thai", "ไทย", WritingScript.Thai)
    ];

    public static IReadOnlyList<string> Codes { get; } = [.. All.Select(language => language.Code)];

    public static bool IsSupported(string? code) => Find(code) is not null;

    public static LanguageInfo? Find(string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? null
            : All.FirstOrDefault(language => language.Code.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The supported code for <paramref name="code"/> (case, region suffix such as en-US), or null.</summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var trimmed = code.Trim();
        var dash = trimmed.IndexOfAny(['-', '_']);
        if (dash > 0) trimmed = trimmed[..dash];
        if (trimmed.Equals("iw", StringComparison.OrdinalIgnoreCase)) trimmed = "he"; // the old Hebrew code
        return Find(trimmed)?.Code;
    }

    public static string EnglishName(string? code) => Find(code)?.EnglishName ?? code ?? "the target language";

    public static string NativeName(string? code) => Find(code)?.NativeName ?? code ?? string.Empty;
}
