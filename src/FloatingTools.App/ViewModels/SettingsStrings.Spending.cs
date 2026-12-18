using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.App.ViewModels;

/// <summary>Settings → AI spending: status, the emergency stop, limits, recovery and recent activity.</summary>
public sealed partial class SettingsStrings
{
    public string StopAllAi => T("Stop all AI requests", "עצירת כל בקשות ה־AI");

    public string StopAllAiName => T("Stop all AI requests in FloatingTools and AI Menu", "עצירת כל בקשות ה־AI ב־FloatingTools וב־AI Menu");

    public string ResumeAi => T("Resume AI requests", "חידוש בקשות AI");

    public string ResumeAiName => T("Resume AI requests within the limits", "חידוש בקשות AI בתוך המגבלות");

    public string StartNewRecord => T("Start a new record", "פתיחת רשומה חדשה");

    public string StartNewRecordName => T("Start a new AI spending record and keep the damaged file", "פתיחת רשומת הוצאות AI חדשה ושמירת הקובץ הפגום");

    public string SpendingScope => T("Applies to FloatingTools and AI Menu.", "חל על FloatingTools ועל AI Menu.");

    public string Acknowledge => T("Acknowledge and continue", "אישור והמשך");

    public string AcknowledgeName => T(
        "Acknowledge the AI requests without a reliable cost and allow new requests",
        "אישור בקשות ה־AI שעלותן לא ודאית והתרת בקשות חדשות");

    public string DailyLimitName => T("Daily AI spending limit in US dollars", "מגבלת הוצאות AI יומית בדולרים");

    public string MonthlyLimitName => T("Monthly AI spending limit in US dollars", "מגבלת הוצאות AI חודשית בדולרים");

    public string RequestLimitName => T("Most one AI request may cost in US dollars", "העלות המרבית של בקשת AI אחת בדולרים");

    public string SaveLimits => T("Save limits", "שמירת המגבלות");

    public string SaveLimitsName => T("Save the AI spending limits for FloatingTools and AI Menu", "שמירת מגבלות הוצאות ה־AI של FloatingTools ו־AI Menu");

    public string ClearActivity => T("Clear activity", "ניקוי הפעילות");

    public string ClearActivityName => T("Clear recent AI activity; amounts already counted still apply", "ניקוי פעילות ה־AI האחרונה; סכומים שכבר נספרו ממשיכים לחול");

    // ------------------------------------------------------------------ status

    public string SpendingUnresolved(int count) => count == 1
        ? T("1 AI request has no reliable cost (the provider gave no token counts, the prompt was longer than any listed price, or its result could not be saved, for example because the app closed while it ran). It is counted at a cautious amount; your provider's bill may differ. No new AI request is sent until you acknowledge this.",
            "לבקשת AI אחת אין עלות ודאית (הספק לא מסר ספירת טוקנים, הבקשה ארוכה מכל מחיר מפורסם, או שלא ניתן היה לשמור את תוצאתה, למשל כי האפליקציה נסגרה בזמן שרצה). היא נספרת בסכום זהיר, והחיוב אצל הספק עשוי להיות שונה. בקשות AI חדשות לא יישלחו עד שתאשרו זאת.")
        : T($"{count} AI requests have no reliable cost (the provider gave no token counts, the prompt was longer than any listed price, or their result could not be saved, for example because the app closed while they ran). They are counted at cautious amounts; your provider's bill may differ. No new AI request is sent until you acknowledge this.",
            $"ל־{count} בקשות AI אין עלות ודאית (הספק לא מסר ספירת טוקנים, הבקשה ארוכה מכל מחיר מפורסם, או שלא ניתן היה לשמור את תוצאתן, למשל כי האפליקציה נסגרה בזמן שרצו). הן נספרות בסכומים זהירים, והחיוב אצל הספק עשוי להיות שונה. בקשות AI חדשות לא יישלחו עד שתאשרו זאת.");

    public string PolicyUnreadable => T(
        "The spending rules could not be read, so no AI request is sent. Save the limits below to fix them (they are saved with AI stopped), then choose Resume.",
        "לא ניתן היה לקרוא את כללי ההוצאות, ולכן לא נשלחות בקשות AI. שמרו את המגבלות שלמטה כדי לתקן אותם (הן נשמרות כשה־AI עצור), ואז בחרו בחידוש.");

    public string LedgerBusy => T("The AI spending record is busy. It is shown again in a moment.", "רשומת הוצאות ה־AI תפוסה. היא תוצג שוב בעוד רגע.");

    public string LedgerUnreadable => T(
        "The AI spending record is missing or could not be read, so no AI request is sent, not even model lists or connection tests. Start a new record below (a damaged file is kept). AI then stays stopped until you choose Resume.",
        "רשומת הוצאות ה־AI חסרה או לא קריאה, ולכן לא נשלחות בקשות AI, גם לא רשימות מודלים או בדיקות חיבור. פתחו רשומה חדשה למטה (קובץ פגום נשמר). ה־AI יישאר עצור עד שתבחרו בחידוש.");

    public string RecordsInconsistent => T(
        "The spending rules are older than the spending record (for example restored from a copy), so no AI request is sent. Save the limits below (they are saved with AI stopped), then choose Resume.",
        "כללי ההוצאות ישנים יותר מרשומת ההוצאות (למשל שוחזרו מגיבוי), ולכן לא נשלחות בקשות AI. שמרו את המגבלות שלמטה (הן נשמרות כשה־AI עצור), ואז בחרו בחידוש.");

    public string AiStoppedStatus => T(
        "External AI is stopped in FloatingTools and AI Menu. Nothing is sent until you resume it.",
        "ה־AI החיצוני עצור ב־FloatingTools וב־AI Menu. דבר לא נשלח עד שתחדשו אותו.");

    public string SpendingStatus(string today, string daily, string month, string monthly, int lastHour) => T(
        $"Today {today} of {daily}. This month {month} of {monthly}. {lastHour} request{(lastHour == 1 ? "" : "s")} in the last hour.",
        $"היום {today} מתוך {daily}. החודש {month} מתוך {monthly}. {(lastHour == 1 ? "בקשה אחת" : $"{lastHour} בקשות")} בשעה האחרונה.");

    public string RunningNow(int count) => T($" {count} running now.", count == 1 ? " בקשה אחת רצה כעת." : $" {count} רצות כעת.");

    public string AccuracyIntro => T(
        "Amounts are FloatingTools' and AI Menu's estimates from token counts and published prices, not your provider's bill. A request whose result is unknown counts at its full reserved amount.",
        "הסכומים הם הערכות של FloatingTools ו־AI Menu לפי ספירת טוקנים ומחירים מפורסמים, לא החשבון מהספק. בקשה שתוצאתה לא ידועה נספרת בכל הסכום ששוריין לה.");

    public string UnknownThisMonth(int count) => T($" This month: {count} with an unknown result.", $" החודש: {count} עם תוצאה לא ידועה.");

    public string UnpricedThisMonth(int count) => T(
        $" {count} could not be priced (a longer prompt than any listed price, or recorded by an older version) and count at their full reserved amount; your provider's bill may be higher.",
        $" ל־{count} לא נמצא מחיר (בקשה ארוכה מכל מחיר מפורסם, או שנרשמו בגרסה ישנה) והן נספרות בכל הסכום ששוריין; החשבון מהספק עשוי להיות גבוה יותר.");

    public string UnlistedModels => T(
        " A model without a listed price is not used, because its cost cannot be limited.",
        " לא משתמשים במודל בלי מחיר מפורסם, כי אי אפשר להגביל את עלותו.");

    public string PriceListStale(string date, int days) => T(
        $"The price list is from {date}, more than {days} days ago, so no external AI request is sent until the app is updated.",
        $"רשימת המחירים מ־{date}, לפני יותר מ־{days} ימים, ולכן לא נשלחות בקשות AI חיצוניות עד שהאפליקציה תתעדכן.");

    public string SpendingWarning(bool today, int percent, string charged, string limit) => T(
        $"{percent}% of {(today ? "today's" : "this month's")} AI spending limit is used ({charged} of {limit}).",
        $"נוצלו {percent}% ממגבלת הוצאות ה־AI {(today ? "היומית" : "החודשית")} ({charged} מתוך {limit}).");

    // ------------------------------------------------------------------ the owner's actions

    public string EnterLimits => T("Enter each limit as an amount in US dollars, for example 1.50.", "הזינו כל מגבלה כסכום בדולרים, למשל 1.50.");

    public string LimitsNotUsable(string? problem, decimal daily, decimal monthly, decimal request) => T(
        $"Those limits can't be used: {problem}. A day's limit can be up to ${daily:0}, a month's up to ${monthly:0} and one request's up to ${request:0}. A limit of 0 blocks every request.",
        $"אי אפשר להשתמש במגבלות האלה. מגבלה יומית יכולה להגיע עד ${daily:0}, חודשית עד ${monthly:0}, ולבקשה אחת עד ${request:0}. מגבלה 0 חוסמת כל בקשה.");

    public string LimitsSavedStopped => T("Limits saved. External AI stays stopped until you choose Resume.", "המגבלות נשמרו. ה־AI החיצוני יישאר עצור עד שתבחרו בחידוש.");

    public string LimitsSaved => T("Limits saved. They apply to FloatingTools and AI Menu.", "המגבלות נשמרו. הן חלות על FloatingTools ועל AI Menu.");

    public string AiStopped => T("External AI is stopped in FloatingTools and AI Menu.", "ה־AI החיצוני נעצר ב־FloatingTools וב־AI Menu.");

    public string AiResumed => T("External AI is on again, within your limits.", "ה־AI החיצוני פועל שוב, בתוך המגבלות שלכם.");

    public string Acknowledged => T(
        "Acknowledged. Those requests still count at their cautious amounts; new AI requests may be sent again.",
        "אושר. הבקשות האלה ממשיכות להיספר בסכומים הזהירים; אפשר לשלוח שוב בקשות AI חדשות.");

    public string ActivityCleared => T("Activity cleared. Amounts already counted still apply to the limits.", "הפעילות נוקתה. סכומים שכבר נספרו ממשיכים לחול על המגבלות.");

    public string RecordWasReadable => T("The record was readable, so nothing changed.", "הרשומה הייתה קריאה, ולכן דבר לא השתנה.");

    public string NewRecordMissing => T(
        "A new record was started. The previous one was missing, so the amounts it held can't be counted: today's and this month's totals start again from zero. External AI stays stopped until you choose Resume.",
        "נפתחה רשומה חדשה. הקודמת הייתה חסרה, ולכן אי אפשר לספור את הסכומים שבה: הסכומים של היום ושל החודש מתחילים שוב מאפס. ה־AI החיצוני יישאר עצור עד שתבחרו בחידוש.");

    public string NewRecordKept(string file) => T(
        $"A new record was started. The damaged file was kept beside it ({file}), but the amounts it held can't be counted: today's and this month's totals start again from zero. External AI stays stopped until you choose Resume.",
        $"נפתחה רשומה חדשה. הקובץ הפגום נשמר לידה ({file}), אבל אי אפשר לספור את הסכומים שבו: הסכומים של היום ושל החודש מתחילים שוב מאפס. ה־AI החיצוני יישאר עצור עד שתבחרו בחידוש.");

    public string RecoverFirst => T("Recover the spending record first: save valid limits, or start a new record.", "קודם צריך לשחזר את רשומת ההוצאות: שמרו מגבלות תקינות, או פתחו רשומה חדשה.");

    public string SpendingFilesUnchanged => T("The AI spending files could not be changed. Nothing changed. Try again.", "לא ניתן היה לשנות את קובצי הוצאות ה־AI. דבר לא השתנה. נסו שוב.");

    public string Outcome(string state) => state switch
    {
        AiSpendingStates.Settled => T("done", "הושלמה"),
        AiSpendingStates.Released => T("not charged", "לא חויבה"),
        AiSpendingStates.Unknown => T("result unknown", "תוצאה לא ידועה"),
        AiSpendingStates.Reserved => T("running", "רצה"),
        _ => state,
    };

    // ------------------------------------------------------------------ refusals

    /// <summary>Why the shared spending rules refused a request (<see cref="AiSpendingCodes"/>), in this language.</summary>
    public string SpendingRefusal(string? code) => AiSpendingRefusalText.For(code, _hebrew);
}
