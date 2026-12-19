using System.Windows.Input;
using FloatingTools.App.Services.Navigation;

namespace FloatingTools.App.Services.Shortcuts;

/// <summary>Where a shortcut works.</summary>
public enum ShortcutScope
{
    /// <summary>Anywhere in Windows (registered with the system).</summary>
    Global,

    /// <summary>Anywhere in FloatingTools (the toolbar and the panel).</summary>
    Application,

    /// <summary>In one tool, or in one kind of surface (a list, a note).</summary>
    Tool,

    /// <summary>In a text box: the text's own editing keys.</summary>
    TextEditor
}

public enum ShortcutGroup { Global, Navigation, Panel, History, Lists, Controller, Notes, QuickChat, Translation, Reader, Text }

/// <summary>One shortcut: what it does, where, and its default keys.</summary>
/// <param name="GestureText">For gestures that are not keys (Ctrl+Click), the text shown instead.</param>
public sealed record ShortcutDefinition(
    string Id,
    ShortcutGroup Group,
    ShortcutScope Scope,
    string NameEn,
    string NameHe,
    IReadOnlyList<ShortcutGesture> Defaults,
    bool IsCustomizable,
    string? GestureText = null);

public static class ShortcutIds
{
    public const string ToggleVisibility = "global.toggle-visibility";
    public const string CaptureAndTranslate = "global.capture-translate";
    public const string CaptureText = "global.capture-text";
    public const string OpenController = "global.open-controller";
    public const string OpenCurrentTool = "global.open-current-tool";
    public const string MoveTool = "settings.move-tool";
    public const string NextTool = "app.next-tool";
    public const string PreviousTool = "app.previous-tool";
    public const string ReturnToPreviousTool = "app.return-to-previous-tool";
    public const string ToolAtPrefix = "app.tool-at-";
    public const string ShortcutGuide = "app.shortcut-guide";
    public const string ZoomIn = "panel.zoom-in";
    public const string ZoomOut = "panel.zoom-out";
    public const string ZoomReset = "panel.zoom-reset";
    public const string ClosePanel = "panel.close";
    public const string Find = "panel.find";
    public const string SettingsBack = "panel.settings-back";
    public const string Undo = "history.undo";
    public const string Redo = "history.redo";

    public static string ToolAt(int position) => ToolAtPrefix + position;
}

/// <summary>
/// Every shortcut FloatingTools has: the one list Settings, the shortcut guide and the key
/// handling read. Global and application shortcuts can be changed; the others are listed with
/// their fixed keys.
/// </summary>
public static class ShortcutCatalog
{
    private static ShortcutGesture G(Key key, ModifierKeys modifiers = ModifierKeys.None) => new(key, modifiers);

    private const ModifierKeys Ctrl = ModifierKeys.Control;
    private const ModifierKeys Alt = ModifierKeys.Alt;
    private const ModifierKeys Shift = ModifierKeys.Shift;

    public static IReadOnlyList<ShortcutDefinition> All { get; } = Build();

    public static ShortcutDefinition? Find(string id) => All.FirstOrDefault(definition => definition.Id == id);

    private static IReadOnlyList<ShortcutDefinition> Build()
    {
        var list = new List<ShortcutDefinition>
        {
            new(ShortcutIds.ToggleVisibility, ShortcutGroup.Global, ShortcutScope.Global,
                "Show or hide FloatingTools", "הצגה או הסתרה של FloatingTools", [G(Key.H, Ctrl | Alt)], true),
            new(ShortcutIds.CaptureAndTranslate, ShortcutGroup.Global, ShortcutScope.Global,
                "Capture screen text and translate", "לכידת טקסט מהמסך ותרגום", [G(Key.T, Ctrl | Alt)], true),
            new(ShortcutIds.CaptureText, ShortcutGroup.Global, ShortcutScope.Global,
                "Capture screen text", "לכידת טקסט מהמסך", [G(Key.C, Ctrl | Alt)], true),
            // No default keys: each takes a combination from every program, so the user chooses it.
            new(ShortcutIds.OpenController, ShortcutGroup.Global, ShortcutScope.Global,
                "Open Controller", "פתיחת הבקר (Controller)", [], true),
            new(ShortcutIds.OpenCurrentTool, ShortcutGroup.Global, ShortcutScope.Global,
                "Open current tool", "פתיחת הכלי הנוכחי", [], true),

            new(ShortcutIds.NextTool, ShortcutGroup.Navigation, ShortcutScope.Application,
                "Next tool", "הכלי הבא", [G(Key.PageDown, Alt)], true),
            new(ShortcutIds.PreviousTool, ShortcutGroup.Navigation, ShortcutScope.Application,
                "Previous tool", "הכלי הקודם", [G(Key.PageUp, Alt)], true),
            new(ShortcutIds.ReturnToPreviousTool, ShortcutGroup.Navigation, ShortcutScope.Application,
                "Return to the last used tool (with this guide open: close it)",
                "חזרה לכלי האחרון שהיה פתוח (כשהמדריך פתוח: סגירת המדריך)", [G(Key.Q, Alt)], true),
        };

        for (var position = 1; position <= ToolOrder.All.Count; position++)
        {
            list.Add(new(ShortcutIds.ToolAt(position), ShortcutGroup.Navigation, ShortcutScope.Application,
                $"Open tool {position} in the order", $"פתיחת הכלי ה־{position} בסדר הכלים",
                [G(Key.D0 + position, Ctrl)], true));
        }

        list.AddRange(
        [
            new(ShortcutIds.ShortcutGuide, ShortcutGroup.Navigation, ShortcutScope.Application,
                "Keyboard shortcuts guide", "מדריך קיצורי המקלדת", [G(Key.F1)], true),

            new(ShortcutIds.ZoomIn, ShortcutGroup.Panel, ShortcutScope.Application,
                "Zoom in", "הגדלה", [G(Key.OemPlus, Ctrl), G(Key.OemPlus, Ctrl | Shift), G(Key.Add, Ctrl)], false),
            new(ShortcutIds.ZoomOut, ShortcutGroup.Panel, ShortcutScope.Application,
                "Zoom out", "הקטנה", [G(Key.OemMinus, Ctrl), G(Key.Subtract, Ctrl)], false),
            new(ShortcutIds.ZoomReset, ShortcutGroup.Panel, ShortcutScope.Application,
                "Reset zoom", "איפוס גודל התצוגה", [G(Key.D0, Ctrl), G(Key.NumPad0, Ctrl)], false),
            new(ShortcutIds.Find, ShortcutGroup.Panel, ShortcutScope.Tool,
                "Search in Settings, Notes, Translation and Calendar", "חיפוש בהגדרות, בפתקים, בתרגום ובלוח השנה", [G(Key.F, Ctrl)], false),
            // Also the mouse's back button. Narrow Settings only: a page goes back to the category list.
            new(ShortcutIds.SettingsBack, ShortcutGroup.Panel, ShortcutScope.Tool,
                "Back to the Settings categories", "חזרה לקטגוריות ההגדרות", [G(Key.Left, Alt)], false),
            // Fixed here so no other shortcut can take these keys from the tool order's rows.
            new(ShortcutIds.MoveTool, ShortcutGroup.Panel, ShortcutScope.Tool,
                "Move a tool in the order (Settings, Tools page)", "הזזת כלי בסדר הכלים (בדף הכלים בהגדרות)",
                [G(Key.Up, Alt), G(Key.Down, Alt)], false),
            new(ShortcutIds.ClosePanel, ShortcutGroup.Panel, ShortcutScope.Application,
                "Close a menu, then the panel; again on the toolbar, reopen it",
                "סגירת תפריט, ואחריו החלונית; לחיצה נוספת בסרגל הכלים פותחת אותה שוב", [G(Key.Escape)], false),

            new(ShortcutIds.Undo, ShortcutGroup.History, ShortcutScope.Application,
                "Undo: the text first, then the tool's last action", "ביטול: קודם בטקסט, ואחר כך הפעולה האחרונה בכלי",
                [G(Key.Z, Ctrl)], false),
            new(ShortcutIds.Redo, ShortcutGroup.History, ShortcutScope.Application,
                "Redo", "ביצוע מחדש", [G(Key.Y, Ctrl), G(Key.Z, Ctrl | Shift)], false),

            new("lists.select-all", ShortcutGroup.Lists, ShortcutScope.Tool,
                "Select all items in the list (outside text boxes)", "בחירת כל הפריטים ברשימה (מחוץ לתיבות טקסט)", [G(Key.A, Ctrl)], false),
            new("lists.toggle", ShortcutGroup.Lists, ShortcutScope.Tool,
                "Add or remove one item from the selection", "הוספה או הסרה של פריט מהבחירה", [], false, "Ctrl+Click"),
            new("lists.range", ShortcutGroup.Lists, ShortcutScope.Tool,
                "Select a range of items", "בחירת טווח פריטים", [], false, "Shift+Click"),
            new("lists.delete", ShortcutGroup.Lists, ShortcutScope.Tool,
                "Delete the selected items (Ctrl+Z restores them)", "מחיקת הפריטים הנבחרים (Ctrl+Z משחזר)", [G(Key.Delete)], false),
            new("lists.clear", ShortcutGroup.Lists, ShortcutScope.Tool,
                "Clear the selection", "ניקוי הבחירה", [G(Key.Escape)], false),

            new("notes.new", ShortcutGroup.Notes, ShortcutScope.Tool, "New note", "פתק חדש", [G(Key.N, Ctrl)], false),
            new("notes.new-temporary", ShortcutGroup.Notes, ShortcutScope.Tool,
                "New temporary note", "פתק זמני חדש", [G(Key.N, Ctrl | Shift)], false),
            new("notes.find-next", ShortcutGroup.Notes, ShortcutScope.Tool,
                "Next or previous match in the note", "התאמה הבאה או הקודמת בפתק", [G(Key.F3), G(Key.F3, Shift)], false),
            new("notes.bold", ShortcutGroup.Notes, ShortcutScope.TextEditor, "Bold", "מודגש", [G(Key.B, Ctrl)], false),
            new("notes.italic", ShortcutGroup.Notes, ShortcutScope.TextEditor, "Italic", "נטוי", [G(Key.I, Ctrl)], false),
            new("notes.link", ShortcutGroup.Notes, ShortcutScope.TextEditor, "Link", "קישור", [G(Key.K, Ctrl)], false),
            new("notes.open-link", ShortcutGroup.Notes, ShortcutScope.TextEditor,
                "Open a link", "פתיחת קישור", [], false, "Ctrl+Click"),
            new("notes.toolbar", ShortcutGroup.Notes, ShortcutScope.TextEditor,
                "Move to the formatting toolbar", "מעבר לסרגל העיצוב", [G(Key.F10, Alt)], false),
            new("notes.rename-image", ShortcutGroup.Notes, ShortcutScope.Tool,
                "Rename the selected image", "שינוי שם התמונה הנבחרת", [G(Key.F2)], false),
            new("notes.delete-block", ShortcutGroup.Notes, ShortcutScope.Tool,
                "Delete the selected image, formula or document", "מחיקת התמונה, הנוסחה או המסמך הנבחרים", [G(Key.Delete)], false),

            new("controller.send", ShortcutGroup.Controller, ShortcutScope.Tool, "Send the instruction to AI Menu", "שליחת ההוראה ל־AI Menu", [G(Key.Return)], false),
            new("controller.new-line", ShortcutGroup.Controller, ShortcutScope.TextEditor,
                "New line in the instruction", "שורה חדשה בהוראה", [G(Key.Return, Shift)], false),

            new("chat.send", ShortcutGroup.QuickChat, ShortcutScope.Tool, "Send", "שליחה", [G(Key.Return)], false),
            new("chat.new-line", ShortcutGroup.QuickChat, ShortcutScope.TextEditor,
                "New line in the message", "שורה חדשה בהודעה", [G(Key.Return, Shift)], false),
            new("chat.paste-image", ShortcutGroup.QuickChat, ShortcutScope.TextEditor,
                "Paste an image as an attachment", "הדבקת תמונה כקובץ מצורף", [G(Key.V, Ctrl)], false),

            new("translation.translate", ShortcutGroup.Translation, ShortcutScope.Tool,
                "Translate", "תרגום", [G(Key.Return)], false),
            new("translation.word-meaning", ShortcutGroup.Translation, ShortcutScope.Tool,
                "Meaning of the selected word", "פירוש המילה הנבחרת", [G(Key.D, Ctrl)], false),

            new("reader.find", ShortcutGroup.Reader, ShortcutScope.Tool, "Search the PDF", "חיפוש ב־PDF", [G(Key.F, Ctrl)], false),
            new("reader.zoom", ShortcutGroup.Reader, ShortcutScope.Tool,
                "Zoom the page", "הגדלה והקטנה של העמוד", [G(Key.OemPlus, Ctrl), G(Key.OemMinus, Ctrl)], false, "Ctrl+Plus / Ctrl+Minus / Ctrl+Wheel"),
            new("reader.ends", ShortcutGroup.Reader, ShortcutScope.Tool,
                "First or last page", "העמוד הראשון או האחרון", [G(Key.Home), G(Key.End)], false),

            new("text.undo", ShortcutGroup.Text, ShortcutScope.TextEditor, "Undo typing", "ביטול הקלדה", [G(Key.Z, Ctrl)], false),
            new("text.select-all", ShortcutGroup.Text, ShortcutScope.TextEditor, "Select all text", "בחירת כל הטקסט", [G(Key.A, Ctrl)], false),
            new("text.copy", ShortcutGroup.Text, ShortcutScope.TextEditor,
                "Copy, cut, paste", "העתקה, גזירה, הדבקה", [G(Key.C, Ctrl), G(Key.X, Ctrl), G(Key.V, Ctrl)], false),
        ]);

        return list.AsReadOnly();
    }

    public static string GroupName(ShortcutGroup group, bool hebrew) => group switch
    {
        ShortcutGroup.Global => hebrew ? "בכל Windows" : "Anywhere in Windows",
        ShortcutGroup.Navigation => hebrew ? "ניווט בין הכלים" : "Moving between tools",
        ShortcutGroup.Panel => hebrew ? "חלונית" : "Panel",
        ShortcutGroup.History => hebrew ? "ביטול וביצוע מחדש" : "Undo and redo",
        ShortcutGroup.Lists => hebrew ? "רשימות (פתקים, שיחות, היסטוריית תרגום)" : "Lists (notes, chats, translation history)",
        ShortcutGroup.Controller => hebrew ? "בקר (Controller)" : "Controller",
        ShortcutGroup.Notes => hebrew ? "פתקים" : "Notes",
        ShortcutGroup.QuickChat => hebrew ? "צ'אט מהיר" : "Quick Chat",
        ShortcutGroup.Translation => hebrew ? "תרגום" : "Translation",
        ShortcutGroup.Reader => hebrew ? "קורא PDF" : "PDF reader",
        ShortcutGroup.Text => hebrew ? "עריכת טקסט" : "Text editing",
        _ => group.ToString()
    };

    public static string ScopeName(ShortcutScope scope, bool hebrew) => scope switch
    {
        ShortcutScope.Global => hebrew ? "גלובלי" : "Global",
        ShortcutScope.Application => hebrew ? "באפליקציה" : "App",
        ShortcutScope.Tool => hebrew ? "בכלי" : "Tool",
        ShortcutScope.TextEditor => hebrew ? "בטקסט" : "Text",
        _ => scope.ToString()
    };
}
