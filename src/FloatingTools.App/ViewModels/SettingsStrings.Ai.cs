using System.Globalization;
using FloatingTools.App.Services.Ai;

namespace FloatingTools.App.ViewModels;

/// <summary>Settings → AI providers: keys, the default model, a model per tool, this session's usage, and provider messages.</summary>
public sealed partial class SettingsStrings
{
    public string ApiKeys => T("API keys", "מפתחות API");

    public string RemoveKey => T("Remove", "הסרה");

    public string RemoveKeyToolTip => T("Remove the securely stored key", "הסרת המפתח השמור");

    public string TestKey => T("Test", "בדיקה");

    public string TestKeyToolTip => T("Checks the key and model with a free metadata request", "בדיקת המפתח והמודל בבקשת מידע חינמית");

    public string SaveKey => T("Save", "שמירה");

    public string SaveKeyToolTip => T("Saves the key encrypted for this Windows user", "המפתח נשמר מוצפן עבור משתמש Windows הזה");

    public string Cancel => T("Cancel", "ביטול");

    public string DefaultProvider => T("Default provider", "ספק ברירת המחדל");

    public string DefaultProviderName => T("Default AI provider", "ספק AI כברירת מחדל");

    public string DefaultModel => T("Default model", "מודל ברירת המחדל");

    public string DefaultModelName => T("Default AI model", "מודל AI כברירת מחדל");

    public string RefreshModels => T("Refresh list", "רענון הרשימה");

    public string RefreshModelsToolTip => T(
        "Asks the provider which models this key can use (free; no text is sent)",
        "שאילת הספק אילו מודלים המפתח יכול להפעיל (חינם; שום טקסט לא נשלח)");

    public string CustomModel => T("Model ID…", "מזהה מודל…");

    public string CustomModelToolTip => T("Use a model identifier that is not listed", "שימוש במזהה מודל שלא מופיע ברשימה");

    public string CustomModelName => T("Default model identifier", "מזהה מודל ברירת המחדל");

    public string ModelPerToolToolTip => T("Choose a different provider or model for one tool", "בחירת ספק או מודל אחרים לכלי מסוים");

    public string Refresh => T("Refresh", "רענון");

    public string Clear => T("Clear", "ניקוי");

    public string ProvidersPrivacyNote => T(
        "Each tool sends requests only to the provider shown for it. What the provider keeps follows its API terms.",
        "כל כלי שולח בקשות רק לספק שמוצג עבורו. מה שהספק שומר נקבע לפי תנאי ה־API שלו.");

    public string InvalidModelId => T(
        "Enter a model identifier (letters, digits and . _ - : / only).",
        "הזינו מזהה מודל (אותיות, ספרות ו־. _ - : / בלבד).");

    public string ModelsAvailable(int count, string provider) =>
        T($"{count} {provider} models available.", $"{count} מודלים של {provider} זמינים.");

    // ------------------------------------------------------------------ keys

    public string KeySaved => T("Saved", "נשמר");

    public string KeyFromEnvironment(string variable, string? masked) => T($"From {variable} {masked}", $"מתוך {variable} {masked}");

    public string NoKey => T("No key", "אין מפתח");

    public string ReplaceKey => T("Replace", "החלפה");

    public string AddKey => T("Add key", "הוספת מפתח");

    public string NewKeyName(string provider) => T($"New {provider} API key", $"מפתח API חדש של {provider}");

    public string EnterKey => T("Enter an API key.", "הזינו מפתח API.");

    public string KeyNotSaved => T("Could not save the API key securely.", "לא ניתן היה לשמור את מפתח ה־API באופן מאובטח.");

    public string KeyNotRemoved => T("Could not remove the API key.", "לא ניתן היה להסיר את מפתח ה־API.");

    public string Testing => T("Testing…", "בודק…");

    public string Connected(string provider, string model) =>
        T($"Connected to {provider}. The key can use {model}.", $"החיבור ל־{provider} תקין. המפתח יכול להפעיל את {model}.");

    public string TestTimedOut => T("The connection test timed out.", "בדיקת החיבור לא הסתיימה בזמן.");

    // ------------------------------------------------------------------ models and tools

    public string CapabilitiesUnknown => T("Capabilities unknown: images are not sent to this model.", "היכולות לא ידועות: תמונות לא נשלחות למודל הזה.");

    public string AcceptsImages => T("Accepts images", "מקבל תמונות");

    public string TextOnly => T("Text only (images are not sent)", "טקסט בלבד (תמונות לא נשלחות)");

    public string ContextTokens(string tokens) => T($"{tokens} context", $"הקשר {tokens}");

    public string OutputTokens(string tokens) => T($"{tokens} output", $"פלט {tokens}");

    public string AppDefaultRoute(string route) => T($"App default ({route})", $"ברירת המחדל ({route})");

    public string ToolModelName(string tool) => T($"{tool} model", $"המודל של {tool}");

    public string PurposeName(AiPurpose purpose) => purpose switch
    {
        AiPurpose.QuickChat => T("Quick Chat", "צ׳אט מהיר"),
        AiPurpose.Translation => T("Translation", "תרגום"),
        AiPurpose.Hover => T("Word hover", "תרגום מילה בריחוף"),
        AiPurpose.NotesEditing => T("Notes editing", "עריכה בפתקים"),
        AiPurpose.NotesFormula => T("Notes formula", "נוסחאות בפתקים"),
        _ => T("Notes Other", "„אחר” בפתקים"),
    };

    // ------------------------------------------------------------------ this session's usage

    public string NoUsage => T("No AI requests yet in this session.", "עדיין אין בקשות AI בהפעלה הזו.");

    public string UsageLine(string provider, string model, int requests, long input, long cached, long output, int withoutCounts)
    {
        var cachedText = cached > 0 ? T($" ({Count(cached)} cached)", $" ({Count(cached)} מהמטמון)") : string.Empty;
        var missing = withoutCounts > 0 ? T($" · {withoutCounts} without counts", $" · {withoutCounts} בלי ספירה") : string.Empty;
        return T(
            $"{provider} {model}: {requests} {(requests == 1 ? "request" : "requests")} · {Count(input)} in{cachedText} · {Count(output)} out{missing}",
            $"{provider} {model}: {(requests == 1 ? "בקשה אחת" : $"{requests} בקשות")} · קלט {Count(input)}{cachedText} · פלט {Count(output)}{missing}");
    }

    public string LastRequest(string purpose, string provider, string model, double seconds, string outcome) =>
        T($"Last: {purpose} · {provider} {model} · {Seconds(seconds)} s · {outcome}",
          $"אחרונה: {purpose} · {provider} {model} · {Seconds(seconds)} שנ׳ · {outcome}");

    public string NoTokenCounts => T("no token counts reported", "לא דווחה ספירת טוקנים");

    public string TokensInOut(long input, long output) => T($"{Count(input)} in / {Count(output)} out", $"קלט {Count(input)} / פלט {Count(output)}");

    public string RequestCancelled => T("cancelled", "בוטלה");

    public string RequestFailed(string? error) => T($"failed ({error})", $"נכשלה ({error})");

    private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string Seconds(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ provider messages

    /// <summary>
    /// A provider's refusal or failure as Settings shows it. The English is the provider layer's own
    /// message (the one every tool shows); Hebrew is by kind, so no provider text is ever passed on.
    /// </summary>
    public string AiProblem(AiProviderException problem) => _hebrew ? AiProblemHebrew(problem.Kind, problem.Provider, problem.SpendingCode) : problem.Message;

    /// <summary>A connection test's answer in this language.</summary>
    public string TestResult(AiConnectionTestResult result, AiProviderId provider, string model)
    {
        if (!_hebrew) return result.Message;
        if (result.Succeeded) return Connected(AiProviderCatalog.Get(provider).DisplayName, model);
        return result.Error switch
        {
            AiErrorKind.Timeout => TestTimedOut,
            AiErrorKind.InvalidRequest when !AiModelCatalog.IsValidModelId(model) => "הזינו מזהה מודל תקין.",
            { } kind => AiProblemHebrew(kind, provider, null),
            null => result.Message,
        };
    }

    private static string AiProblemHebrew(AiErrorKind kind, AiProviderId? provider, string? spendingCode)
    {
        var name = provider is { } id ? AiProviderCatalog.Get(id).DisplayName : "ספק ה־AI";
        return kind switch
        {
            AiErrorKind.NotConfigured => provider is null
                ? "לא הוגדר ספק AI. הוסיפו מפתח API בהגדרות."
                : $"חסר מפתח API של {name}. הוסיפו אותו בהגדרות.",
            AiErrorKind.InvalidCredentials => $"מפתח ה־API של {name} לא תקין או לא מורשה.",
            AiErrorKind.PermissionDenied => $"מפתח ה־API של {name} לא מורשה לבקשה הזו.",
            AiErrorKind.RateLimited => $"הגעתם למגבלת הקצב של {name}. נסו שוב מאוחר יותר.",
            AiErrorKind.QuotaExceeded => $"הגעתם למכסה או למגבלת החיוב של {name}.",
            AiErrorKind.Timeout => "בקשת ה־AI לא הסתיימה בזמן.",
            AiErrorKind.Network => "אין גישה לשירות ה־AI. בדקו את החיבור.",
            AiErrorKind.ProviderUnavailable => $"{name} לא זמין כרגע. נסו שוב מאוחר יותר.",
            AiErrorKind.ModelUnavailable => $"המודל שנבחר לא זמין למפתח הזה של {name}. בחרו מודל אחר בהגדרות.",
            AiErrorKind.InvalidRequest => $"{name} לא יכול לקבל את הבקשה הזו.",
            AiErrorKind.ContextTooLong => "הבקשה ארוכה מכפי שהמודל יכול לקבל.",
            AiErrorKind.OutputLimit => "התשובה נקטעה במגבלת האורך שלה.",
            AiErrorKind.Refused => $"{name} סירב לענות לבקשה הזו.",
            AiErrorKind.EmptyResponse => "ספק ה־AI החזיר תשובה ריקה.",
            AiErrorKind.InvalidResponse => "ספק ה־AI החזיר תשובה שאי אפשר להשתמש בה.",
            AiErrorKind.StreamInterrupted => "התשובה נעצרה לפני שהסתיימה.",
            AiErrorKind.Incomplete => "ספק ה־AI החזיר תשובה חלקית.",
            AiErrorKind.UnsupportedInput => "לא ידוע שהמודל שנבחר מקבל תמונות. בחרו מודל שמקבל תמונות או הסירו את התמונה.",
            AiErrorKind.SpendingLimit or AiErrorKind.AiDisabled => Services.Ai.Spending.AiSpendingRefusalText.For(spendingCode ?? (kind == AiErrorKind.AiDisabled ? Services.Ai.Spending.AiSpendingCodes.AiDisabled : null), hebrew: true),
            AiErrorKind.PrivacyBlocked => $"לא משתמשים ב־{name}: FloatingTools לא יכול לוודא שהמפתח שייך לפרויקט בתשלום. בחרו OpenAI או Anthropic. דבר לא נשלח.",
            _ => "לא ניתן היה להשלים את בקשת ה־AI.",
        };
    }
}
