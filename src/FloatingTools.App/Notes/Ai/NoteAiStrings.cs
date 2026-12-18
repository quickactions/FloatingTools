using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;

namespace FloatingTools.App.Notes.Ai;

/// <summary>
/// The words of the Notes AI controls, in the app's display language (Hebrew or English).
/// Short labels sit on the toolbar; the longer descriptions are their tooltips.
/// </summary>
public sealed record NoteAiStrings
{
    public required bool IsRightToLeft { get; init; }

    /// <summary>The language answers are written in, as a provider reads it.</summary>
    public required string AnswerLanguage { get; init; }

    public required string Ai { get; init; }
    public required string AiToolTip { get; init; }
    public required string Back { get; init; }
    public required string BackToFormatting { get; init; }
    public required string Rewrite { get; init; }
    public required string RewriteToolTip { get; init; }
    public required string Correct { get; init; }
    public required string CorrectToolTip { get; init; }
    public required string Translate { get; init; }
    public required string TranslateToolTip { get; init; }
    public required string Formula { get; init; }
    public required string FormulaToolTip { get; init; }
    public required string Other { get; init; }
    public required string OtherToolTip { get; init; }
    public required string More { get; init; }
    public required string InstructionHint { get; init; }
    public required string InstructionName { get; init; }
    public required string Send { get; init; }
    public required string Working { get; init; }
    public required string Cancel { get; init; }
    public required string TranslateTo { get; init; }
    public required string Hebrew { get; init; }
    public required string English { get; init; }
    public required string Replace { get; init; }
    public required string ReplaceToolTip { get; init; }
    public required string InsertBelow { get; init; }
    public required string InsertBelowToolTip { get; init; }
    public required string Copy { get; init; }
    public required string Copied { get; init; }
    public required string QuickChat { get; init; }
    public required string QuickChatToolTip { get; init; }
    public required string Close { get; init; }
    public required string Retry { get; init; }
    public required string ChooseFormula { get; init; }
    public required string ResultName { get; init; }
    public required string ConvertedLocally { get; init; }
    public required string NoChanges { get; init; }
    public required string TextChanged { get; init; }
    public required string ReadOnly { get; init; }
    public required string SelectionTooLong { get; init; }
    public required string InstructionTooLong { get; init; }
    public required string NothingSelected { get; init; }
    public required string FormulaNotDrawable { get; init; }
    public required string FormulaNotUnderstood { get; init; }
    public required string EmptyReply { get; init; }
    public required string QuickChatBusy { get; init; }
    public required string NotConfigured { get; init; }
    public required string Unauthorized { get; init; }
    public required string RateLimited { get; init; }
    public required string Timeout { get; init; }
    public required string Offline { get; init; }
    public required string ProviderUnavailable { get; init; }
    public required string InvalidResponse { get; init; }
    public required string Blocked { get; init; }
    public required string PrivacyBlocked { get; init; }
    public required string ModelUnavailable { get; init; }
    public required string Rejected { get; init; }

    /// <summary>The button beside a failure that Settings can fix (its tooltip names the place).</summary>
    public required string Settings { get; init; }

    public string Failure(NoteAiFailureKind kind) => kind switch
    {
        NoteAiFailureKind.NotConfigured => NotConfigured,
        NoteAiFailureKind.Unauthorized => Unauthorized,
        NoteAiFailureKind.RateLimited => RateLimited,
        NoteAiFailureKind.Timeout => Timeout,
        NoteAiFailureKind.Offline => Offline,
        NoteAiFailureKind.ProviderUnavailable => ProviderUnavailable,
        NoteAiFailureKind.Blocked => Blocked,
        NoteAiFailureKind.ModelUnavailable => ModelUnavailable,
        NoteAiFailureKind.Rejected => Rejected,
        _ => InvalidResponse,
    };

    /// <summary>
    /// A failure in words that say what to do: a spending refusal names the limit (or the stop),
    /// a provider not used says so. Never the provider's own text.
    /// </summary>
    public string Failure(NoteAiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.InnerException is not AiProviderException provider) return Failure(exception.Kind);
        return provider.Kind switch
        {
            AiErrorKind.SpendingLimit => AiSpendingRefusalText.For(provider.SpendingCode, IsRightToLeft),
            AiErrorKind.AiDisabled => AiSpendingRefusalText.For(provider.SpendingCode ?? AiSpendingCodes.AiDisabled, IsRightToLeft),
            AiErrorKind.PrivacyBlocked => PrivacyBlocked,
            AiErrorKind.ContextTooLong => SelectionTooLong,
            _ => Failure(exception.Kind),
        };
    }

    public string Label(NoteAiAction action) => action switch
    {
        NoteAiAction.Rewrite => Rewrite,
        NoteAiAction.Correct => Correct,
        NoteAiAction.Translate => Translate,
        NoteAiAction.Formula => Formula,
        _ => Other,
    };

    public string ToolTip(NoteAiAction action) => action switch
    {
        NoteAiAction.Rewrite => RewriteToolTip,
        NoteAiAction.Correct => CorrectToolTip,
        NoteAiAction.Translate => TranslateToolTip,
        NoteAiAction.Formula => FormulaToolTip,
        _ => OtherToolTip,
    };

    public static NoteAiStrings For(ApplicationDisplayLanguage language) =>
        language == ApplicationDisplayLanguage.Hebrew ? HebrewStrings : EnglishStrings;

    public static NoteAiStrings EnglishStrings { get; } = new()
    {
        IsRightToLeft = false,
        AnswerLanguage = "English",
        Ai = "AI",
        AiToolTip = "AI: rewrite, correct, translate, make a formula, or ask about the selected text",
        Back = "Back",
        BackToFormatting = "Back to formatting",
        Rewrite = "Rewrite",
        RewriteToolTip = "Rewrite: clearer wording, same meaning",
        Correct = "Correct",
        CorrectToolTip = "Correct spelling, grammar and punctuation",
        Translate = "Translate",
        TranslateToolTip = "Translate between Hebrew and English",
        Formula = "Formula",
        FormulaToolTip = "Turn math written in words into a formula",
        Other = "Other",
        OtherToolTip = "Type your own instruction or question",
        More = "More AI actions",
        InstructionHint = "Ask or tell AI what to do",
        InstructionName = "AI instruction",
        Send = "Send (Enter)",
        Working = "Working…",
        Cancel = "Cancel",
        TranslateTo = "Translate to",
        Hebrew = "Hebrew",
        English = "English",
        Replace = "Replace",
        ReplaceToolTip = "Replace the selected text (Ctrl+Z undoes it)",
        InsertBelow = "Insert below",
        InsertBelowToolTip = "Keep the selected text and add this on a new line below it",
        Copy = "Copy",
        Copied = "Copied",
        QuickChat = "Quick Chat",
        QuickChatToolTip = "Continue with this answer in Quick Chat",
        Close = "Close",
        Retry = "Try again",
        ChooseFormula = "Which one did you mean?",
        ResultName = "AI result",
        ConvertedLocally = "AI is unavailable: converted with the built-in formula shortcuts.",
        NoChanges = "Nothing to change: the text is already fine.",
        TextChanged = "The text changed, so the result was not applied.",
        ReadOnly = "This note is read-only.",
        SelectionTooLong = "The selection is too long for AI. Select a shorter part.",
        InstructionTooLong = "The instruction is too long.",
        NothingSelected = "Select some text first.",
        FormulaNotDrawable = "AI returned a formula that Notes cannot draw. Your text is unchanged.",
        FormulaNotUnderstood = "This does not read as math. Your text is unchanged.",
        EmptyReply = "AI returned nothing. Try again.",
        QuickChatBusy = "Quick Chat is busy right now; the answer is shown here.",
        NotConfigured = "Add an API key for the selected AI provider in Settings to use AI.",
        Unauthorized = "The AI provider's API key is invalid or not authorized.",
        RateLimited = "The AI quota or rate limit was reached. Try again later.",
        Timeout = "AI took too long to answer. Try again.",
        Offline = "No network connection.",
        ProviderUnavailable = "The AI service is unavailable right now. Try again later.",
        InvalidResponse = "AI returned an unusable reply. Try again.",
        Blocked = "A setting stopped this AI request. Nothing was sent.",
        PrivacyBlocked = "This AI provider isn't used, for privacy reasons. Choose OpenAI or Anthropic in Settings. Nothing was sent.",
        ModelUnavailable = "The chosen AI model isn't available for this key. Choose another model in Settings.",
        Rejected = "The AI provider couldn't accept this request.",
        Settings = "Settings",
    };

    public static NoteAiStrings HebrewStrings { get; } = new()
    {
        IsRightToLeft = true,
        AnswerLanguage = "Hebrew",
        Ai = "AI",
        AiToolTip = "AI: ניסוח, תיקון, תרגום, נוסחה או שאלה על הטקסט המסומן",
        Back = "חזרה",
        BackToFormatting = "חזרה לעיצוב",
        Rewrite = "נסח",
        RewriteToolTip = "ניסוח מחדש: ברור יותר, אותה משמעות",
        Correct = "תקן",
        CorrectToolTip = "תיקון כתיב, דקדוק ופיסוק",
        Translate = "תרגם",
        TranslateToolTip = "תרגום בין עברית לאנגלית",
        Formula = "נוסחה",
        FormulaToolTip = "הפיכת מתמטיקה שכתובה במילים לנוסחה",
        Other = "אחר",
        OtherToolTip = "הוראה או שאלה משלך",
        More = "פעולות AI נוספות",
        InstructionHint = "מה לעשות, או שאלה",
        InstructionName = "הוראה ל-AI",
        Send = "שליחה (Enter)",
        Working = "עובד…",
        Cancel = "ביטול",
        TranslateTo = "לתרגם ל:",
        Hebrew = "עברית",
        English = "אנגלית",
        Replace = "החלף",
        ReplaceToolTip = "החלפת הטקסט המסומן (Ctrl+Z מבטל)",
        InsertBelow = "הוסף מתחת",
        InsertBelowToolTip = "הטקסט המסומן נשאר, והתוצאה נוספת בשורה חדשה מתחתיו",
        Copy = "העתק",
        Copied = "הועתק",
        QuickChat = "Quick Chat",
        QuickChatToolTip = "המשך השיחה על התשובה הזו ב-Quick Chat",
        Close = "סגירה",
        Retry = "ניסיון נוסף",
        ChooseFormula = "לאיזו נוסחה התכוונת?",
        ResultName = "תוצאת AI",
        ConvertedLocally = "ה-AI לא זמין: ההמרה נעשתה עם קיצורי הנוסחאות המובנים.",
        NoChanges = "אין מה לשנות: הטקסט כבר תקין.",
        TextChanged = "הטקסט השתנה, ולכן התוצאה לא הוחלה.",
        ReadOnly = "הפתק הזה לקריאה בלבד.",
        SelectionTooLong = "הטקסט המסומן ארוך מדי ל-AI. יש לסמן חלק קצר יותר.",
        InstructionTooLong = "ההוראה ארוכה מדי.",
        NothingSelected = "קודם מסמנים טקסט.",
        FormulaNotDrawable = "ה-AI החזיר נוסחה ש-Notes לא יכול לצייר. הטקסט שלך לא השתנה.",
        FormulaNotUnderstood = "זה לא נקרא כמתמטיקה. הטקסט שלך לא השתנה.",
        EmptyReply = "ה-AI לא החזיר דבר. אפשר לנסות שוב.",
        QuickChatBusy = "Quick Chat עסוק כרגע; התשובה מוצגת כאן.",
        NotConfigured = "כדי להשתמש ב-AI יש להוסיף בהגדרות מפתח API לספק שנבחר.",
        Unauthorized = "מפתח ה-API של ספק ה-AI לא תקין או לא מורשה.",
        RateLimited = "הגעת למכסת ה-AI או למגבלת הקצב. אפשר לנסות שוב מאוחר יותר.",
        Timeout = "ה-AI לא ענה בזמן. אפשר לנסות שוב.",
        Offline = "אין חיבור לרשת.",
        ProviderUnavailable = "שירות ה-AI לא זמין כרגע. אפשר לנסות שוב מאוחר יותר.",
        InvalidResponse = "ה-AI החזיר תשובה שאי אפשר להשתמש בה. אפשר לנסות שוב.",
        Blocked = "הגדרה עצרה את בקשת ה-AI. דבר לא נשלח.",
        PrivacyBlocked = "לא משתמשים בספק ה-AI הזה, משיקולי פרטיות. אפשר לבחור OpenAI או Anthropic בהגדרות. דבר לא נשלח.",
        ModelUnavailable = "מודל ה-AI שנבחר לא זמין למפתח הזה. אפשר לבחור מודל אחר בהגדרות.",
        Rejected = "ספק ה-AI לא יכול לקבל את הבקשה הזו.",
        Settings = "הגדרות",
    };
}
