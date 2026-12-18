using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

/// <summary>Settings → AI Menu control: access, pairing, the connection and the permissions.</summary>
public sealed partial class SettingsStrings
{
    public string AiMenuIntro => T(
        "Lets Adaptive AI Menu work in FloatingTools within the permissions below. It never deletes anything, and it does not read your notes, chats or events.",
        "מאפשר ל־Adaptive AI Menu לפעול ב־FloatingTools בתוך ההרשאות שלמטה. הוא אף פעם לא מוחק דבר, ולא קורא את הפתקים, הצ׳אטים או האירועים שלכם.");

    public string AiMenuControl => T("AI Menu control", "בקרת AI Menu");

    public string On => T("On", "פועל");

    public string Off => T("Off", "כבוי");

    public string Pair => T("Pair", "הצמדה");

    public string PairName => T("Pair FloatingTools with the AI Menu program shown", "הצמדת FloatingTools לתוכנת AI Menu שמוצגת");

    public string Ignore => T("Ignore", "התעלמות");

    public string IgnoreName => T("Ignore the program shown; it is not paired", "התעלמות מהתוכנה שמוצגת; היא לא מוצמדת");

    public string ForgetAiMenu => T("Forget AI Menu", "שכחת AI Menu");

    public string ForgetAiMenuName => T("Forget the AI Menu program FloatingTools is paired with", "שכחת תוכנת AI Menu ש־FloatingTools מוצמד אליה");

    public string ResetPermissions => T("Reset permissions", "איפוס ההרשאות");

    public string ResetPermissionsName => T("Reset AI Menu permissions to their defaults", "איפוס הרשאות AI Menu לברירת המחדל");

    public string BoundClient(string? path) => path is null
        ? T("Always allow applies to the first AI Menu that uses it; another program is then asked again.",
            "„תמיד לאפשר” חל על ה־AI Menu הראשון שמשתמש בו; תוכנה אחרת תישאל שוב.")
        : T("Always allow applies to AI Menu at " + path + ". Another program is asked again.",
            "„תמיד לאפשר” חל על AI Menu שנמצא ב־" + path + ". תוכנה אחרת תישאל שוב.");

    public string PairedAiMenu(string? path) => path is null
        ? T("No AI Menu is paired. Until you pair one here, FloatingTools sends nothing to AI Menu and serves nothing to it.",
            "אין AI Menu מוצמד. עד שתצמידו אחד כאן, FloatingTools לא שולח דבר ל־AI Menu ולא משרת אותו.")
        : T("FloatingTools exchanges Controller messages only with AI Menu at " + path + ". Another program gets nothing and is refused.",
            "FloatingTools מחליף הודעות Controller רק עם AI Menu שנמצא ב־" + path + ". תוכנה אחרת לא מקבלת דבר ונדחית.");

    public string PendingAiMenu(string path) => T(
        "A program at " + path + " asked to work with FloatingTools as AI Menu. Pair it only if this is where you installed Adaptive AI Menu.",
        "תוכנה שנמצאת ב־" + path + " ביקשה לעבוד עם FloatingTools בתור AI Menu. הצמידו אותה רק אם זה המקום שבו התקנתם את Adaptive AI Menu.");

    public string NotPaired => T(
        "Not paired: the program changed or settings could not be saved. Retry from AI Menu.",
        "לא הוצמד: התוכנה השתנתה או שלא ניתן היה לשמור את ההגדרות. נסו שוב מ־AI Menu.");

    // ------------------------------------------------------------------ the connection

    public string ControllerConnected(string operation, string time, string status) =>
        T($"Connected. Last request: {operation} at {time} ({status}).", $"מחובר. בקשה אחרונה: {operation} ב־{time} ({status}).");

    public string ControllerWaiting => T("On. Waiting for AI Menu.", "פועל. ממתין ל־AI Menu.");

    public string ControllerNameTaken => T("Another program already answers AI Menu, so this FloatingTools does not.", "תוכנה אחרת כבר עונה ל־AI Menu, ולכן FloatingTools הזה לא עונה.");

    public string ControllerFailed => T("The connection for AI Menu could not start.", "לא ניתן היה להפעיל את החיבור ל־AI Menu.");

    public string ControllerStarting => T("Starting…", "מתחיל…");

    public string ControllerOff => T("Off. AI Menu cannot see or change FloatingTools.", "כבוי. AI Menu לא יכול לראות או לשנות את FloatingTools.");

    public string ControllerStatusWord(ControllerStatus status) => status switch
    {
        ControllerStatus.Succeeded => T("done", "בוצע"),
        ControllerStatus.Busy => T("busy", "תפוס"),
        ControllerStatus.Conflict => T("changed since, not undone", "השתנה בינתיים, לא בוטל"),
        ControllerStatus.Denied => T("refused", "נדחה"),
        ControllerStatus.Unavailable => T("unavailable", "לא זמין"),
        ControllerStatus.NothingToDo => T("nothing to do", "אין מה לעשות"),
        _ => T("failed", "נכשל"),
    };

    public string NothingChanged => T("nothing to change", "אין מה לשנות");

    public string ControllerOperation(string operation) => operation switch
    {
        ControllerOperations.Hello => T("connect", "התחברות"),
        ControllerOperations.StateRead => T("read the state", "קריאת המצב"),
        ControllerOperations.Activate => T("open a tool", "פתיחת כלי"),
        ControllerOperations.Next => T("next tool", "הכלי הבא"),
        ControllerOperations.Previous => T("previous tool", "הכלי הקודם"),
        ControllerOperations.ReturnToPrevious => T("return to the previous tool", "חזרה לכלי הקודם"),
        ControllerOperations.PanelOpen => T("open the panel", "פתיחת החלונית"),
        ControllerOperations.PanelClose => T("close the panel", "סגירת החלונית"),
        ControllerOperations.AppShow => T("show FloatingTools", "הצגת FloatingTools"),
        ControllerOperations.AppHide => T("hide FloatingTools", "הסתרת FloatingTools"),
        ControllerOperations.Dock => T("dock", "עגינה"),
        ControllerOperations.AppearanceSet => T("appearance", "מראה"),
        ControllerOperations.PanelSetSize => T("panel size", "גודל החלונית"),
        ControllerOperations.PanelZoom => T("zoom", "זום"),
        ControllerOperations.OrderMove => T("move a tool", "הזזת כלי"),
        ControllerOperations.OrderReset => T("reset the tool order", "איפוס סדר הכלים"),
        ControllerOperations.HistoryUndo => T("undo", "ביטול"),
        ControllerOperations.HistoryRedo => T("redo", "ביצוע מחדש"),
        ControllerOperations.BatchRun => T("several steps", "כמה צעדים"),
        ControllerOperations.CapabilitiesRead => T("read capabilities", "קריאת היכולות"),
        ControllerOperations.SettingsRead => T("read settings", "קריאת ההגדרות"),
        ControllerOperations.PageOpen => T("open a page", "פתיחת דף"),
        ControllerOperations.ShortcutSet => T("shortcut", "קיצור מקשים"),
        ControllerOperations.NotesOpen => T("open a note", "פתיחת פתק"),
        ControllerOperations.NotesCreate => T("create a note", "יצירת פתק"),
        ControllerOperations.NotesAppend => T("add to a note", "הוספה לפתק"),
        ControllerOperations.NotesRead => T("read a note", "קריאת פתק"),
        ControllerOperations.CalendarShowDate => T("show a date", "הצגת תאריך"),
        ControllerOperations.CalendarAddEvent => T("add an event", "הוספת אירוע"),
        ControllerOperations.CalendarRead => T("read events", "קריאת אירועים"),
        ControllerOperations.QuickChatNew => T("new Quick Chat conversation", "שיחה חדשה בצ׳אט המהיר"),
        ControllerOperations.QuickChatDraft => T("Quick Chat draft", "טיוטה בצ׳אט המהיר"),
        ControllerOperations.TranslationPrepare => T("put text in Translation", "הכנסת טקסט לתרגום"),
        ControllerOperations.TranslationTranslate => T("translate", "תרגום"),
        ControllerOperations.TextCaptureStart => T("start a capture", "התחלת לכידה"),
        ControllerOperations.ConversationCopy => T("copy the conversation", "העתקת השיחה"),
        ControllerOperations.ConversationToNote => T("conversation to a note", "שיחה לפתק"),
        _ => T("request", "בקשה"),
    };

    // ------------------------------------------------------------------ permissions

    public string PolicyName(ControllerPermissionPolicy policy) => policy switch
    {
        ControllerPermissionPolicy.Allow => T("Always allow", "תמיד לאפשר"),
        ControllerPermissionPolicy.Ask => T("Ask first", "לשאול קודם"),
        _ => T("Deny", "לחסום"),
    };

    /// <summary>A permission's name, the same words Settings search finds it by.</summary>
    public string PermissionTitle(ControllerPermissionCategory category)
    {
        var (english, hebrew) = SettingsSearch.PermissionName(category);
        return T(english, hebrew);
    }

    public string PermissionDescription(ControllerPermissionCategory category, bool canChoose) => category switch
    {
        ControllerPermissionCategory.LocalContent => T("Titles stay in FloatingTools; nothing is sent to AI Menu.", "הכותרות נשארות ב־FloatingTools; דבר לא נשלח ל־AI Menu."),
        ControllerPermissionCategory.ItemCreate => T("Nothing existing is replaced. Ctrl+Z in the tool takes it back.", "שום דבר קיים לא מוחלף. Ctrl+Z בכלי מבטל את השינוי."),
        ControllerPermissionCategory.ExternalSend => T("Asked every time: the request shows the text and the provider.", "נשאל בכל פעם: הבקשה מציגה את הטקסט ואת הספק."),
        ControllerPermissionCategory.ContentDisclosure when !canChoose => T("Not available yet: it needs a real-provider evaluation first.", "עדיין לא זמין: נדרשת קודם הערכה מול ספק אמיתי."),
        ControllerPermissionCategory.ContentDisclosure => T("The content goes to AI Menu and its AI provider.", "התוכן עובר ל־AI Menu ולספק ה־AI שלו."),
        ControllerPermissionCategory.Destructive => T("Never from the Controller. Delete in the tool itself.", "אף פעם לא דרך ה־Controller. מוחקים בכלי עצמו."),
        _ => string.Empty,
    };

    public string PermissionName(string title) => T("AI Menu permission: " + title, "הרשאת AI Menu: " + title);
}
