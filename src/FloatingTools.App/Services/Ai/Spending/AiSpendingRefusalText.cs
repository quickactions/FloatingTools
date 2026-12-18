namespace FloatingTools.App.Services.Ai.Spending;

/// <summary>
/// Why the shared spending rules refused a request, in a few words for a tool's message (English or
/// Hebrew). The ledger's own <see cref="AiSpendingDecision.Message"/> is the long English wording
/// for logs and AI Menu; these are what Settings and Notes show beside a link to the setting.
/// </summary>
public static class AiSpendingRefusalText
{
    public static string For(string? code, bool hebrew) => hebrew ? Hebrew(code) : English(code);

    private static string English(string? code) => code switch
    {
        AiSpendingCodes.AiDisabled => "External AI is stopped. Resume it in Settings → AI spending.",
        AiSpendingCodes.DailyLimit => "Today's AI spending limit was reached. Nothing was sent.",
        AiSpendingCodes.MonthlyLimit => "This month's AI spending limit was reached. Nothing was sent.",
        AiSpendingCodes.RequestLimit => "This request could cost more than one request may. Nothing was sent.",
        AiSpendingCodes.ProviderLimit => "This provider's monthly spending limit was reached. Nothing was sent.",
        AiSpendingCodes.RateLimit => "Too many AI requests in the last hour. Nothing was sent. Try again later.",
        AiSpendingCodes.Concurrency => "Too many AI requests are running at once. Nothing was sent. Try again when one finishes.",
        AiSpendingCodes.LedgerBusy => "The AI spending record is busy. Nothing was sent. Try again.",
        AiSpendingCodes.SpendingUnresolved => "Some AI costs need your acknowledgement before AI is used again. Nothing was sent.",
        AiSpendingCodes.PolicyInvalid or AiSpendingCodes.LedgerUnreadable or AiSpendingCodes.RecordsInconsistent =>
            "The AI spending record needs attention, so no AI request is sent.",
        AiSpendingCodes.PriceUnknown => "This model has no listed price, so its cost can't be limited. Nothing was sent. Choose a listed model.",
        AiSpendingCodes.PriceStale => "The AI price list is out of date, so nothing is sent until the app is updated.",
        _ => "The AI spending rules did not allow this request. Nothing was sent.",
    };

    private static string Hebrew(string? code) => code switch
    {
        AiSpendingCodes.AiDisabled => "ה־AI החיצוני עצור. אפשר לחדש אותו בהגדרות ← הוצאות AI.",
        AiSpendingCodes.DailyLimit => "הגעתם למגבלת הוצאות ה־AI היומית. דבר לא נשלח.",
        AiSpendingCodes.MonthlyLimit => "הגעתם למגבלת הוצאות ה־AI החודשית. דבר לא נשלח.",
        AiSpendingCodes.RequestLimit => "הבקשה הזו עלולה לעלות יותר מהמותר לבקשה אחת. דבר לא נשלח.",
        AiSpendingCodes.ProviderLimit => "הגעתם למגבלה החודשית של הספק הזה. דבר לא נשלח.",
        AiSpendingCodes.RateLimit => "יותר מדי בקשות AI בשעה האחרונה. דבר לא נשלח. נסו שוב מאוחר יותר.",
        AiSpendingCodes.Concurrency => "יותר מדי בקשות AI רצות בבת אחת. דבר לא נשלח. נסו שוב כשאחת תסתיים.",
        AiSpendingCodes.LedgerBusy => "רשומת הוצאות ה־AI תפוסה. דבר לא נשלח. נסו שוב.",
        AiSpendingCodes.SpendingUnresolved => "יש עלויות AI שמחכות לאישור שלכם לפני שימוש נוסף ב־AI. דבר לא נשלח.",
        AiSpendingCodes.PolicyInvalid or AiSpendingCodes.LedgerUnreadable or AiSpendingCodes.RecordsInconsistent =>
            "רשומת הוצאות ה־AI דורשת טיפול, ולכן לא נשלחות בקשות AI.",
        AiSpendingCodes.PriceUnknown => "למודל הזה אין מחיר מפורסם, ולכן אי אפשר להגביל את עלותו. דבר לא נשלח. בחרו מודל מהרשימה.",
        AiSpendingCodes.PriceStale => "רשימת מחירי ה־AI לא עדכנית, ולכן דבר לא נשלח עד שהאפליקציה תתעדכן.",
        _ => "כללי הוצאות ה־AI לא התירו את הבקשה. דבר לא נשלח.",
    };
}
