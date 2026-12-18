using FloatingTools.App.Models;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.ViewModels;

/// <summary>Settings → Privacy &amp; security: each provider's published API terms.</summary>
public sealed partial class SettingsStrings
{
    public string PrivacyTermsNote => T(
        "These are each provider's published API terms on the date shown. FloatingTools cannot see your account, contract or organization settings, and does not claim zero data retention.",
        "אלה תנאי ה־API שכל ספק פרסם, נכון לתאריך שמוצג. FloatingTools לא רואה את החשבון, החוזה או הגדרות הארגון שלכם, ולא טוען שהמידע לא נשמר כלל.");

    public string NoFallbackProvider => T("No provider is used as a fallback for another.", "אף ספק לא משמש גיבוי לספק אחר.");

    public string ProviderTermsName(string provider) => T($"{provider}: full terms", $"{provider}: התנאים המלאים");

    public string CheckedOn(string date) => T($"Checked {date}", $"נבדק ב־{date}");

    /// <summary>Whether a provider is used, and why not (never collapsed).</summary>
    public string ProviderPrivacyStatus(AiProviderPrivacyInfo info) => _hebrew ? info.Provider switch
    {
        AiProviderId.Gemini => "לא בשימוש: FloatingTools לא יכול לוודא שהמפתח שייך לפרויקט בתשלום (עם חיוב מופעל).",
        _ => "בשימוש.",
    } : info.Status;

    /// <summary>The provider's published terms by subject, in the order Settings shows them.</summary>
    public IReadOnlyList<string> ProviderPrivacyDetails(AiProviderPrivacyInfo info) => _hebrew
        ? HebrewPrivacyDetails(info.Provider)
        : [info.Training, info.Retention, info.AbuseMonitoring, info.Caching, info.AccountConfiguration, info.Eligibility, info.WhatFloatingToolsSets];

    private static IReadOnlyList<string> HebrewPrivacyDetails(AiProviderId provider) => provider switch
    {
        AiProviderId.OpenAI =>
        [
            "אימון: תוכן שנשלח ב־API לא משמש לאימון המודלים של OpenAI, אלא אם הארגון בחר בכך.",
            "שמירה: יומני ניטור שימוש לרעה נשמרים עד 30 יום כברירת מחדל. store=false רק מונע מ־OpenAI לשמור את מצב השיחה; זו לא אי־שמירה מלאה (zero\u00A0data\u00A0retention).",
            "ניטור שימוש לרעה: מסווגים אוטומטיים; תוכן שסומן עשוי להישמר זמן רב יותר ולהיבדק בידי אנשים.",
            "מטמון: הבקשות נשמרות במטמון אוטומטית, בדרך כלל לכ־30 דקות במודלים הנוכחיים.",
            "החשבון שלכם: אי־שמירה מלאה או ניטור מותאם קיימים רק באישור של OpenAI לארגון שלכם; FloatingTools לא רואה ולא משנה זאת.",
            "זכאות: תנאי העסקים של OpenAI והמדינות הנתמכות חלים על החשבון שלכם.",
            "FloatingTools שולח כל בקשה עם store=false, ולא מבקש מטמון ארוך יותר או שמירה ברקע.",
        ],
        AiProviderId.Anthropic =>
        [
            "אימון: תוכן API מסחרי לא משמש לאימון (משוב שתבחרו לשלוח עשוי לשמש).",
            "שמירה: נמחק תוך 30 יום כברירת מחדל; תוכן שמערכות הבטיחות סימנו עשוי להישמר עד שנתיים.",
            "ניטור שימוש לרעה: מערכות אמון ובטיחות אוטומטיות, בכל הסדר חשבון.",
            "מטמון: רק כשבקשה מבקשת זאת; FloatingTools אף פעם לא מבקש.",
            "החשבון שלכם: אי־שמירה מלאה (zero\u00A0data\u00A0retention) דורשת אישור של Anthropic לארגון שלכם; FloatingTools לא רואה ולא משנה זאת.",
            "זכאות: התנאים המסחריים של Anthropic והמדינות הנתמכות חלים על החשבון שלכם.",
            "שום תוספת: חלים תנאי ה־API המסחריים הרגילים.",
        ],
        _ =>
        [
            "אימון: שימוש שלא בתשלום עשוי לשמש לשיפור מוצרי Google; פרויקטים בתשלום (עם חיוב מופעל) לא משמשים לכך.",
            "שמירה: שימוש בתשלום נרשם ביומן לזמן מוגבל שלא צוין, לזיהוי שימוש לרעה.",
            "ניטור שימוש לרעה: שימוש שלא בתשלום עשוי להיקרא ולהיות מתויג בידי בודקים אנושיים.",
            "מטמון: מטמון מובלע בצד של Google.",
            "החשבון שלכם: התנאים בתשלום תלויים בחשבון החיוב של הפרויקט, ורק Google AI Studio מציג אותו.",
            "זכאות: גיל 18 ומעלה; באזור הכלכלי האירופי, בבריטניה ובשווייץ מותר להציע למשתמשים רק שירותים בתשלום.",
            "דבר לא נשלח ל־Gemini.",
        ],
    };
}
