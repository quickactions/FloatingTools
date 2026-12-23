using System.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Services;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// The text of application Settings in English and Hebrew, in one place (this file and its
/// partial files by page). Each instance is one language and never changes: a Settings view takes
/// the instance for the app's language (<see cref="SettingsNavigationViewModel.Text"/>), the pages
/// bind to it through <see cref="SettingsTextExtension"/> and the view models are handed it
/// (<see cref="ISettingsText"/>), so switching the language switches everything at once.
/// Technical names stay as they are in both languages: FloatingTools, AI Menu, provider and model
/// names, keys such as Ctrl+F, amounts in US$, file names and paths.
/// </summary>
public sealed partial class SettingsStrings
{
    private readonly bool _hebrew;

    private SettingsStrings(bool hebrew) => _hebrew = hebrew;

    public static SettingsStrings English { get; } = new(false);

    public static SettingsStrings Hebrew { get; } = new(true);

    public static SettingsStrings For(ApplicationDisplayLanguage language) =>
        language == ApplicationDisplayLanguage.Hebrew ? Hebrew : English;

    public bool IsHebrew => _hebrew;

    /// <summary>The direction of Settings in this language (Hebrew: right to left).</summary>
    public FlowDirection FlowDirection => _hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>For left-to-right text (an address) inside the page: its lines start at the page's start edge.</summary>
    public TextAlignment StartAlignment => _hebrew ? TextAlignment.Right : TextAlignment.Left;

    private string T(string english, string hebrew) => _hebrew ? KeepKeysTogether(hebrew) : english;

    private static readonly System.Text.RegularExpressions.Regex KeyPlus =
        new(@"(?<=\b(?:Ctrl|Alt|Shift|Win))\+(?=\S)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// In right-to-left text WPF may break a line inside "Ctrl+Z" and show it as "Ctrl … Z+". A word
    /// joiner (U+2060, invisible) on each side of the + keeps the keys on one line, in their order.
    /// </summary>
    internal static string KeepKeysTogether(string text) =>
        text.Contains('+') ? KeyPlus.Replace(text, "\u2060+\u2060") : text;

    // ------------------------------------------------------------------ navigation

    public string Title(SettingsPage page) => page switch
    {
        SettingsPage.General => T("General", "כללי"),
        SettingsPage.Tools => T("Tools", "כלים"),
        SettingsPage.Shortcuts => T("Keyboard shortcuts", "קיצורי מקשים"),
        SettingsPage.AiProviders => T("AI providers", "ספקי AI"),
        SettingsPage.AiSpending => T("AI spending", "הוצאות AI"),
        SettingsPage.AiMenuControl => T("AI Menu control", "בקרת AI Menu"),
        SettingsPage.Privacy => T("Privacy & security", "פרטיות ואבטחה"),
        _ => T("Help & about", "עזרה ומידע"),
    };

    public string Description(SettingsPage page) => page switch
    {
        SettingsPage.General => T("Theme, style, panel size, languages", "ערכת נושא, סגנון, גודל החלונית, שפות"),
        SettingsPage.Tools => T("Order and each tool's settings", "סדר הכלים וההגדרות של כל כלי"),
        SettingsPage.Shortcuts => T("Change the keys", "שינוי המקשים"),
        SettingsPage.AiProviders => T("API keys and models", "מפתחות API ומודלים"),
        SettingsPage.AiSpending => T("Limits, Stop and activity", "מגבלות, עצירה ופעילות"),
        SettingsPage.AiMenuControl => T("Pairing and permissions", "הצמדה והרשאות"),
        SettingsPage.Privacy => T("What providers do with your text", "מה הספקים עושים עם הטקסט שלך"),
        _ => T("Guides, version, licenses", "מדריכים, גרסה, רישיונות"),
    };

    public string CategoriesName => T("Settings categories", "קטגוריות ההגדרות");

    /// <summary>The panel's title while Settings shows.</summary>
    public string PanelTitle => T("FloatingTools Settings", "הגדרות");

    public string Back => T("Back", "חזרה");

    public string HideCategories => T("Hide categories", "הסתרת הקטגוריות");

    public string ShowCategories => T("Show categories", "הצגת הקטגוריות");

    public string NeedsAttention => T("Needs your attention", "דורש את תשומת לבך");

    public string SearchPlaceholder => T("Search", "חיפוש");

    public string SearchToolTip => T("Search settings (Ctrl+F)", "חיפוש בהגדרות (Ctrl+F)");

    public string SearchName => T("Search settings", "חיפוש בהגדרות");

    public string SearchResultsName => T("Search results", "תוצאות החיפוש");

    public string NoResults => T("No setting matches. Try another word.", "אין הגדרה מתאימה. נסו מילה אחרת.");

    public string AttentionName => T("Waiting for you", "ממתין לך");

    // ------------------------------------------------------------------ General

    public string Appearance => T("Appearance", "מראה");

    public string Theme => T("Theme", "ערכת נושא");

    public string AppearanceStyle => T("Style", "סגנון");

    public string StyleSlate => T("Slate", "צפחה");

    public string StylePaper => T("Paper", "נייר");

    public string StyleInk => T("Ink", "דיו");

    public string StyleMono => T("Mono", "מונו");

    public string StyleGraphiteTint => T("Graphite Tint", "גרפיט צבעוני");

    /// <summary>A colour style's name, as Settings lists it.</summary>
    public string StyleName(AppAppearanceStyle style) => style switch
    {
        AppAppearanceStyle.Paper => StylePaper,
        AppAppearanceStyle.Ink => StyleInk,
        AppAppearanceStyle.Mono => StyleMono,
        AppAppearanceStyle.GraphiteTint => StyleGraphiteTint,
        _ => StyleSlate,
    };

    public string PanelSize => T("Panel size", "גודל החלונית");

    public string Standard => T("Standard", "רגיל");

    public string Large => T("Large", "גדול");

    public string Zoom => T("Zoom", "זום");

    public string ZoomIn => T("Zoom in (Ctrl+Plus)", "הגדלה (Ctrl+Plus)");

    public string ZoomOut => T("Zoom out (Ctrl+Minus)", "הקטנה (Ctrl+Minus)");

    public string ResetZoom => T("Reset", "איפוס");

    public string ResetZoomName => T("Reset zoom (Ctrl+0)", "איפוס הזום (Ctrl+0)");

    public string Language => T("Language", "שפה");

    public string AppLanguage => T("App language", "שפת האפליקציה");

    public string MyLanguage => T("My language", "השפה שלי");

    public string MyLanguageNote => T("Translations go into this language.", "התרגום נעשה אל השפה הזו.");

    public string SecondLanguage => T("Second language", "שפה שנייה");

    public string SecondLanguageNote => T("Text already in my language is translated into this one.", "טקסט שכבר בשפה שלי מתורגם לשפה הזו.");

    public string FollowSystem => T("System", "לפי המערכת");

    public string Dark => T("Dark", "כהה");

    public string Light => T("Light", "בהיר");

    public string CouldNotSave => T("Could not save settings.", "לא ניתן היה לשמור את ההגדרות.");

    // ------------------------------------------------------------------ Tools

    public string ToolSettings => T("Settings of each tool", "ההגדרות של כל כלי");

    public string TranslationSettings => T("Translation", "תרגום");

    public string NotesSettings => T("Notes", "פתקים");

    public string QuickChatSettings => T("Quick Chat", "צ׳אט מהיר");

    public string CalendarSettings => T("Calendar", "לוח שנה");

    public string OpenToolSettings(string tool) => T($"Open the settings of {tool}", $"פתיחת ההגדרות של {tool}");

    // ------------------------------------------------------------------ AI

    public string ModelPerTool => T("Model per tool", "מודל לכל כלי");

    public string UsageThisSession => T("Tokens this session", "טוקנים בהפעלה הזו");

    public string Limits => T("Limits (US$)", "מגבלות (דולר)");

    public string DailyLimit => T("Day", "יום");

    public string MonthlyLimit => T("Month", "חודש");

    public string RequestLimit => T("One request", "בקשה אחת");

    public string LimitsNotSaved => T("Not saved yet", "עוד לא נשמר");

    public string HowAmountsAreEstimated => T("How amounts are estimated", "איך הסכומים מחושבים");

    public string RecentActivity => T("Recent activity (no content is kept)", "פעילות אחרונה (תוכן לא נשמר)");

    public string ProviderDetails => T("Full terms", "התנאים המלאים");

    public string Pairing => T("Pairing", "הצמדה");

    public string Permissions => T("Permissions", "הרשאות");

    // ------------------------------------------------------------------ Help & about

    public string Help => T("Help", "עזרה");

    public string ShortcutGuide => T("Keyboard shortcuts guide", "מדריך קיצורי המקשים");

    public string FormulaGuide => T("Formula guide", "מדריך הנוסחאות");

    public string About => T("About", "מידע");

    public string VersionText(string version) => T("FloatingTools " + version, "FloatingTools " + version);

    public string License => T("License (MIT)", "רישיון (MIT)");

    public string ThirdPartyNotices => T("Third-party notices", "הודעות על רכיבי צד שלישי");

    public string LicensesFolder => T("Open-source licenses folder", "תיקיית הרישיונות של הקוד הפתוח");

    public string Security => T("Security", "אבטחה");

    public string SecurityReporting => T(
        "Report a suspected vulnerability privately to the repository owner. Don't open a public issue, and don't include real API keys or personal data.",
        "דווחו על חשד לפגיעות באופן פרטי לבעלים של המאגר. אל תפתחו דיווח ציבורי, ואל תצרפו מפתחות API אמיתיים או מידע אישי.");

    public string SecurityDetails => T("Security and privacy details", "פרטים על אבטחה ופרטיות");

    public string FileMissing(string name) => T($"{name} was not found next to FloatingTools.", $"הקובץ {name} לא נמצא ליד FloatingTools.");

    public string FileNotOpened(string name) => T($"{name} could not be opened.", $"לא ניתן לפתוח את {name}.");
}
