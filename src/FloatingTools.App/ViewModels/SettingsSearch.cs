using System.Globalization;
using System.Text;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Shortcuts;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// One searchable setting: its name in both languages, everyday words for it, and where it is.
/// A result for a tool's own setting opens that tool's settings page instead (<see cref="ToolLink"/>).
/// </summary>
/// <param name="Sensitive">
/// A security setting (AI Menu access, its permissions): its control is shown, never focused,
/// so a stray arrow key can't change it.
/// </param>
public sealed record SettingsSearchEntry(
    string Id,
    SettingsLocation Location,
    string English,
    string Hebrew,
    string Words,
    SettingsToolLink? ToolLink = null,
    bool Sensitive = false)
{
    public string Title(bool hebrew) => hebrew ? Hebrew : English;
}

/// <summary>A search result as the list shows it: the setting and its category.</summary>
public sealed class SettingsSearchResult(SettingsSearchEntry entry, string title, string category)
{
    public SettingsSearchEntry Entry { get; } = entry;

    public string Title { get; } = title;

    public string Category { get; } = category;

    public string AutomationName => $"{Title}, {Category}";
}

/// <summary>
/// The fixed index of Settings: every setting's English and Hebrew names and common synonyms.
/// It holds labels only, never values: no keys, paths, notes, chats, events or any other personal
/// data is indexed, and nothing is read from the pages to build it.
/// </summary>
public static class SettingsSearch
{
    /// <summary>The most results the list shows.</summary>
    public const int MaximumResults = 12;

    public static IReadOnlyList<SettingsSearchEntry> Entries { get; } = Build();

    /// <summary>
    /// The entries every word of <paramref name="query"/> matches, best first. A word matches the
    /// start of a word in the name (in either language), the synonyms or the category; Hebrew
    /// words also match without a leading ה, ו, ב, ל, מ, ש or כ, and a longer form of an indexed
    /// word ("keys", "מפתחות") matches it.
    /// </summary>
    public static IReadOnlyList<SettingsSearchEntry> Find(string? query)
    {
        var words = Words(query);
        if (words.Count == 0) return [];
        var scored = new List<(SettingsSearchEntry Entry, int Score, int Order)>();
        for (var index = 0; index < Entries.Count; index++)
        {
            var entry = Entries[index];
            var score = Score(entry, words, Normalize(query!));
            if (score > 0) scored.Add((entry, score, index));
        }

        return [.. scored.OrderByDescending(item => item.Score).ThenBy(item => item.Order).Take(MaximumResults).Select(item => item.Entry)];
    }

    // ------------------------------------------------------------------ matching

    /// <summary>Each entry's words, normalized once: its names, then its synonyms and category.</summary>
    private static readonly Dictionary<SettingsSearchEntry, (string[] Names, string[] Others)> IndexWords =
        Entries.ToDictionary(entry => entry, entry => (
            Indexed($"{entry.English} {entry.Hebrew}"),
            Indexed($"{entry.Words} {SettingsStrings.English.Title(entry.Location.Page)} {SettingsStrings.Hebrew.Title(entry.Location.Page)}")));

    /// <summary>The words, and each Hebrew word without its one-letter prefixes ("הפרטיות" is found by "פרטיות").</summary>
    private static string[] Indexed(string text) => [.. Words(text).SelectMany(Variants).Distinct()];

    private static int Score(SettingsSearchEntry entry, IReadOnlyList<string> query, string wholeQuery)
    {
        var indexed = IndexWords[entry];

        var total = 0;
        foreach (var word in query)
        {
            var best = 0;
            foreach (var candidate in Variants(word))
            {
                foreach (var name in indexed.Names)
                    best = Math.Max(best, name == candidate ? 6 : NearlyEqual(name, candidate) ? 5 : Matches(name, candidate) ? 4 : 0);
                if (best >= 4) continue;
                foreach (var other in indexed.Others)
                    best = Math.Max(best, other == candidate ? 2 : Matches(other, candidate) ? 1 : 0);
            }

            if (best == 0) return 0;
            total += best;
        }

        // Several words that open the name, in order, rank first ("panel size" → Panel size).
        if (query.Count > 1
            && (Normalize(entry.English).StartsWith(wholeQuery, StringComparison.Ordinal)
                || Normalize(entry.Hebrew).StartsWith(wholeQuery, StringComparison.Ordinal)))
            total += 3;
        // A category ranks after its own settings, unless it is asked for by its exact name.
        if (entry.Location.Anchor is null)
            total += Normalize(entry.English) == wholeQuery || Normalize(entry.Hebrew) == wholeQuery ? 6 : -3;
        return Math.Max(total, 1);
    }

    /// <summary>The same word but for a plural or a short ending ("key" and "keys", "מפתח" and "מפתחות").</summary>
    private static bool NearlyEqual(string indexed, string word) =>
        word.Length >= 3 && Math.Abs(indexed.Length - word.Length) <= 2
        && (indexed.StartsWith(word, StringComparison.Ordinal) || word.StartsWith(indexed, StringComparison.Ordinal));

    private static bool Matches(string indexed, string word) =>
        indexed.StartsWith(word, StringComparison.Ordinal)
        // "keys" finds "key", "מפתחות" finds "מפתח": a longer form of an indexed word.
        || indexed.Length >= 3 && word.Length - indexed.Length <= 3 && word.StartsWith(indexed, StringComparison.Ordinal);

    /// <summary>The word, and the word without Hebrew's one-letter prefixes (ה, ו, ב, ל, מ, ש, כ; up to two).</summary>
    private static IEnumerable<string> Variants(string word)
    {
        yield return word;
        var current = word;
        for (var stripped = 0; stripped < 2 && current.Length >= 4 && IsHebrewPrefix(current[0]); stripped++)
        {
            current = current[1..];
            yield return current;
        }
    }

    private static bool IsHebrewPrefix(char letter) => letter is 'ה' or 'ו' or 'ב' or 'ל' or 'מ' or 'ש' or 'כ';

    private static List<string> Words(string? text)
    {
        var normalized = Normalize(text);
        return [.. normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct()];
    }

    /// <summary>Lower case, no niqqud or accents, Hebrew final letters as their regular form, punctuation as spaces.</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var builder = new StringBuilder(text.Length);
        foreach (var letter in text.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(letter);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) continue;
            builder.Append(letter switch
            {
                'ך' => 'כ',
                'ם' => 'מ',
                'ן' => 'נ',
                'ף' => 'פ',
                'ץ' => 'צ',
                // Geresh and gershayim belong to the word ("צ׳אט").
                '׳' or '״' or '\'' => '\0',
                _ when char.IsLetterOrDigit(letter) || letter == '+' => letter,
                _ => ' ',
            });
        }

        return builder.ToString().Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
    }

    // ------------------------------------------------------------------ the index

    private static IReadOnlyList<SettingsSearchEntry> Build()
    {
        var list = new List<SettingsSearchEntry>();

        void Add(string id, SettingsPage page, string? anchor, string english, string hebrew, string words,
            string? item = null, SettingsToolLink? tool = null, bool sensitive = false) =>
            list.Add(new(id, new SettingsLocation(page, anchor, item), english, hebrew, words, tool, sensitive));

        // General
        Add("theme", SettingsPage.General, "AppearanceComboBox", "Theme", "ערכת נושא",
            "dark light mode appearance colour color system night black white מצב כהה בהיר מראה צבע לילה שחור לבן");
        Add("appearance-style", SettingsPage.General, "AppearanceStyleComboBox", "Style", "סגנון",
            "appearance look colours colors slate paper ink mono graphite tint accent warm green gray grey סגנון מראה צבעים צפחה נייר דיו מונו גרפיט");
        Add("panel-size", SettingsPage.General, "PanelSizeComboBox", "Panel size", "גודל החלונית",
            "large standard wide narrow width bigger window גדול רגיל רחב צר רוחב חלון");
        Add("zoom", SettingsPage.General, "ZoomText", "Zoom", "זום",
            "scale magnify bigger smaller text size ctrl+plus ctrl+minus הגדלה הקטנה גודל טקסט גופן");
        Add("app-language", SettingsPage.General, "AppLanguageComboBox", "App language", "שפת האפליקציה",
            "language interface hebrew english right to left rtl menus שפה ממשק עברית אנגלית ימין לשמאל תפריטים");
        Add("my-language", SettingsPage.General, "MyLanguageComboBox", "My language", "השפה שלי",
            "translate into translation target primary language שפה תרגום יעד ראשית");
        Add("second-language", SettingsPage.General, "SecondLanguageComboBox", "Second language", "שפה שנייה",
            "translation secondary other language שפה תרגום משנית נוספת");

        // Tools
        Add("tool-order", SettingsPage.Tools, "ToolOrderSection", "Tool order", "סדר הכלים",
            "reorder move arrange toolbar position first last סידור הזזה סרגל כלים מיקום ראשון אחרון");
        Add("translation-settings", SettingsPage.Tools, "ToolSettingsLinks", "Translation settings", "הגדרות התרגום",
            "translate translator model history limit captured text word meanings hover dictionary תרגום מתרגם היסטוריה מודל מילים פירוש מילון",
            tool: SettingsToolLink.TranslationSettings);
        Add("notes-settings", SettingsPage.Tools, "ToolSettingsLinks", "Notes settings", "הגדרות הפתקים",
            "notes note font typeface size alignment text פתקים פתק גופן גודל יישור טקסט",
            tool: SettingsToolLink.NotesSettings);
        Add("quick-chat-settings", SettingsPage.Tools, "ToolSettingsLinks", "Quick Chat settings", "הגדרות הצ׳אט המהיר",
            "chat conversation model instructions צאט שיחה מודל הוראות",
            tool: SettingsToolLink.QuickChatSettings);
        Add("calendar-settings", SettingsPage.Tools, "ToolSettingsLinks", "Calendar settings", "הגדרות לוח השנה",
            "calendar week first day sunday monday holidays default view month לוח שנה שבוע יום ראשון שני חגים תצוגה חודש",
            tool: SettingsToolLink.CalendarSettings);

        // Keyboard shortcuts: each changeable one, by its own name.
        foreach (var shortcut in ShortcutCatalog.All.Where(definition => definition.IsCustomizable))
        {
            Add("shortcut:" + shortcut.Id, SettingsPage.Shortcuts, "ShortcutList", shortcut.NameEn, shortcut.NameHe,
                "shortcut keys hotkey key combination keyboard קיצור מקשים מקש צירוף מקלדת", item: shortcut.Id);
        }

        Add("reset-shortcuts", SettingsPage.Shortcuts, "ResetAllShortcutsButton", "Reset all shortcuts", "איפוס כל הקיצורים",
            "default restore keys shortcut ברירת מחדל שחזור מקשים קיצור");

        // AI providers
        Add("api-keys", SettingsPage.AiProviders, "ApiKeysHeading", "API keys", "מפתחות API",
            "key credential secret token account add replace remove test connect provider openai anthropic claude gemini google "
            + "מפתח סיסמה חשבון הוספה החלפה הסרה בדיקה חיבור ספק");
        foreach (var provider in AiProviderCatalog.All)
        {
            Add("api-key:" + provider.Id, SettingsPage.AiProviders, "ApiKeyList", $"{provider.DisplayName} API key", $"מפתח API של {provider.DisplayName}",
                "key credential secret token מפתח", item: provider.Id.ToString());
        }

        Add("default-provider", SettingsPage.AiProviders, "DefaultProviderComboBox", "Default provider", "ספק ברירת המחדל",
            "ai provider service company openai anthropic gemini ספק שירות חברה");
        Add("default-model", SettingsPage.AiProviders, "DefaultModelComboBox", "Default model", "מודל ברירת המחדל",
            "ai model gpt claude gemini refresh list model id identifier custom images מודל רשימה מזהה תמונות");
        Add("model-per-tool", SettingsPage.AiProviders, "ToolRoutesExpander", "Model per tool", "מודל לכל כלי",
            "translation notes chat each tool different model מודל תרגום פתקים צאט כלי");
        Add("tokens", SettingsPage.AiProviders, "UsageExpander", "Tokens this session", "טוקנים בהפעלה הזו",
            "usage tokens count session שימוש טוקנים ספירה");

        // AI spending
        Add("stop-ai", SettingsPage.AiSpending, "AiSpendingStatusText", "Stop all AI requests", "עצירת כל בקשות ה־AI",
            "emergency stop resume pause turn off disable kill switch halt block "
            + "עצירה חירום חידוש המשך השהיה כיבוי חסימה", sensitive: true);
        Add("spending-status", SettingsPage.AiSpending, "AiSpendingStatusText", "AI spending today and this month", "הוצאות AI היום והחודש",
            "spent cost money usage status dollars הוצאה עלות כסף שימוש מצב דולר", sensitive: true);
        Add("spending-limits", SettingsPage.AiSpending, "AiSpendingLimitsHeading", "Spending limits", "מגבלות הוצאה",
            "limit budget cap maximum money dollars daily monthly per request save מגבלה תקציב תקרה מקסימום כסף דולר יומי חודשי בקשה שמירה");
        Add("daily-limit", SettingsPage.AiSpending, "AiSpendingDailyLimitBox", "Daily spending limit", "מגבלת הוצאה יומית",
            "day today budget limit יום היום תקציב מגבלה");
        Add("monthly-limit", SettingsPage.AiSpending, "AiSpendingMonthlyLimitBox", "Monthly spending limit", "מגבלת הוצאה חודשית",
            "month budget limit חודש תקציב מגבלה");
        Add("request-limit", SettingsPage.AiSpending, "AiSpendingRequestLimitBox", "Limit for one request", "מגבלה לבקשה אחת",
            "single request per request maximum בקשה בודדת מקסימום");
        Add("unresolved", SettingsPage.AiSpending, "AiSpendingUnresolvedText", "Unresolved AI costs", "עלויות AI לא פתורות",
            "acknowledge unknown cost uncertain אישור עלות לא ידועה", sensitive: true);
        Add("spending-estimate", SettingsPage.AiSpending, "AiSpendingAccuracyExpander", "How amounts are estimated", "איך הסכומים מחושבים",
            "price list estimate accuracy prices מחירון הערכה דיוק מחירים");
        Add("spending-activity", SettingsPage.AiSpending, "AiSpendingActivityExpander", "Recent AI activity", "פעילות AI אחרונה",
            "history log activity requests clear פעילות היסטוריה יומן בקשות ניקוי");

        // AI Menu control
        Add("ai-menu-control", SettingsPage.AiMenuControl, "ControllerSection", "AI Menu control", "בקרת AI Menu",
            "controller adaptive ai menu access on off enable allow control בקר גישה הפעלה כיבוי שליטה", sensitive: true);
        Add("pairing", SettingsPage.AiMenuControl, "ControllerPairingHeading", "AI Menu pairing", "הצמדת AI Menu",
            "pair ignore forget connect connection trusted program path הצמדה צימוד התעלמות שכחה חיבור תוכנה נתיב", sensitive: true);
        Add("permissions", SettingsPage.AiMenuControl, "ControllerPermissionsHeading", "AI Menu permissions", "הרשאות AI Menu",
            "permission allow deny ask approve always access reset הרשאה אישור דחייה שאלה תמיד גישה איפוס", sensitive: true);
        foreach (var category in ControllerPermissions.Categories)
        {
            var (english, hebrew) = PermissionName(category);
            Add("permission:" + category, SettingsPage.AiMenuControl, "ControllerPermissionsList", english, hebrew,
                "permission allow ask הרשאה אישור", item: category.ToString(), sensitive: true);
        }

        // Privacy & security
        Add("provider-privacy", SettingsPage.Privacy, "AiProviderPrivacyList", "Provider privacy terms", "תנאי הפרטיות של הספקים",
            "privacy data retention training logs terms policy used blocked gdpr "
            + "פרטיות מידע שמירה אימון יומנים תנאים מדיניות חסום");
        foreach (var provider in AiProviderCatalog.All)
        {
            Add("privacy:" + provider.Id, SettingsPage.Privacy, "AiProviderPrivacyList", $"{provider.DisplayName} privacy", $"פרטיות {provider.DisplayName}",
                "privacy terms training retention פרטיות תנאים אימון", item: provider.Id.ToString());
        }

        // Help & about
        Add("shortcut-guide", SettingsPage.Help, "ShortcutGuideButton", "Keyboard shortcuts guide", "מדריך קיצורי המקשים",
            "help f1 all shortcuts list עזרה כל הקיצורים רשימה");
        Add("formula-guide", SettingsPage.Help, "FormulaGuideButton", "Formula guide", "מדריך הנוסחאות",
            "math formula equation latex help מתמטיקה נוסחה משוואה עזרה");
        Add("version", SettingsPage.Help, "VersionText", "Version", "גרסה", "about build release מידע");
        Add("license", SettingsPage.Help, "LicenseButton", "License and notices", "רישיון והודעות",
            "licence license third party open source notices רישיון קוד פתוח צד שלישי");
        Add("security-reporting", SettingsPage.Help, "SecurityHeading", "Report a security problem", "דיווח על בעיית אבטחה",
            "security vulnerability report bug אבטחה פרצה דיווח באג");

        // Each category by its own name, after its settings.
        foreach (var page in Enum.GetValues<SettingsPage>())
            Add("page:" + page, page, null, SettingsStrings.English.Title(page), SettingsStrings.Hebrew.Title(page),
                SettingsStrings.English.Description(page) + " " + SettingsStrings.Hebrew.Description(page));
        return list;
    }

    /// <summary>The permission's name as Settings shows it, and in Hebrew.</summary>
    internal static (string English, string Hebrew) PermissionName(ControllerPermissionCategory category) => category switch
    {
        ControllerPermissionCategory.AppControl => ("Open tools, pages and windows", "פתיחת כלים, דפים וחלונות"),
        ControllerPermissionCategory.SettingsRead => ("Read settings and shortcuts", "קריאת הגדרות וקיצורים"),
        ControllerPermissionCategory.SettingsChange => ("Change appearance, layout and shortcuts", "שינוי מראה, פריסה וקיצורים"),
        ControllerPermissionCategory.LocalContent => ("Find and open notes by name", "מציאה ופתיחה של פתקים לפי שם"),
        ControllerPermissionCategory.ItemCreate => ("Create notes and events, add text, prepare drafts", "יצירת פתקים ואירועים, הוספת טקסט וטיוטות"),
        ControllerPermissionCategory.ExternalSend => ("Send text to the translation provider", "שליחת טקסט לספק התרגום"),
        ControllerPermissionCategory.ContentDisclosure => ("Share notes or events with AI Menu", "שיתוף פתקים או אירועים עם AI Menu"),
        _ => ("Delete anything", "מחיקה של כל דבר"),
    };
}
