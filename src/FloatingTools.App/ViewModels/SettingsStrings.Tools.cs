using FloatingTools.App.Models;
using FloatingTools.App.Services.Shortcuts;

namespace FloatingTools.App.ViewModels;

/// <summary>Settings → Tools and Settings → Keyboard shortcuts.</summary>
public sealed partial class SettingsStrings
{
    // ------------------------------------------------------------------ Tools

    public string ToolOrderHeading => T("Tool order", "סדר הכלים");

    public string ToolOrderNote => T(
        "Drag a tool, or use its arrows (Alt+Up, Alt+Down). The toolbar, the panel's arrows and Ctrl+1…5 follow this order.",
        "גררו כלי, או השתמשו בחצים שלו (Alt+Up,‏ Alt+Down). סרגל הכלים, החצים בחלונית ו־Ctrl+1…5 פועלים לפי הסדר הזה.");

    public string ToolOrderRowHelp => T("Alt+Up or Alt+Down moves the tool", "Alt+Up או Alt+Down מזיזים את הכלי");

    public string MoveUp => T("Move up (Alt+Up)", "הזזה למעלה (Alt+Up)");

    public string MoveUpName => T("Move up", "הזזה למעלה");

    public string MoveDown => T("Move down (Alt+Down)", "הזזה למטה (Alt+Down)");

    public string MoveDownName => T("Move down", "הזזה למטה");

    public string ResetToolOrder => T("Reset to default", "איפוס לברירת המחדל");

    public string ResetToolOrderName => T("Reset the tool order to the default", "איפוס סדר הכלים לברירת המחדל");

    public string DefaultOrderRestored => T("Default order restored. Ctrl+Z undoes it.", "סדר ברירת המחדל שוחזר. Ctrl+Z מבטל זאת.");

    public string ToolMoved(ToolId tool, int position) =>
        T($"{ToolName(tool)} moved to position {position}. Ctrl+Z undoes it.", $"{ToolName(tool)} הועבר למקום {position}. Ctrl+Z מבטל זאת.");

    public string ToolPosition(ToolId tool, int position) => T($"{ToolName(tool)}, position {position}", $"{ToolName(tool)}, מקום {position}");

    /// <summary>A tool's name as the toolbar shows it (the Controller keeps its name in both languages).</summary>
    public string ToolName(ToolId tool) => tool switch
    {
        ToolId.Translation => T("Translation", "תרגום"),
        ToolId.Notes => T("Notes", "פתקים"),
        ToolId.QuickChat => T("Quick Chat", "צ׳אט מהיר"),
        ToolId.Calendar => T("Calendar", "לוח שנה"),
        _ => "Controller",
    };

    // ------------------------------------------------------------------ Keyboard shortcuts

    public string ShortcutsNote => T(
        "Press a shortcut's keys button, then the new keys (Esc cancels, Backspace turns it off). A shortcut marked Not set does nothing until you give it keys.",
        "לחצו על כפתור המקשים של קיצור, ואז הקישו את המקשים החדשים (Esc מבטל, Backspace מכבה את הקיצור). קיצור שמסומן „לא הוגדר” לא פועל עד שתבחרו לו מקשים.");

    public string ShortcutsListName => T("Keyboard shortcuts", "קיצורי מקשים");

    public string ChangeKeys => T("Change the keys", "שינוי המקשים");

    public string ChangeKeysHelp => T(
        "Press Enter, then the new keys. Escape cancels, Backspace turns the shortcut off.",
        "הקישו Enter ואז את המקשים החדשים. Esc מבטל, Backspace מכבה את הקיצור.");

    public string RestoreDefaultKeys => T("Restore the default keys", "שחזור מקשי ברירת המחדל");

    public string AllShortcuts => T("All shortcuts", "כל הקיצורים");

    public string AllShortcutsName => T("Show all keyboard shortcuts", "הצגת כל קיצורי המקשים");

    public string ResetAllShortcuts => T("Reset all", "איפוס הכול");

    public string ResetAllShortcutsName => T("Restore the default keys of all shortcuts", "שחזור מקשי ברירת המחדל של כל הקיצורים");

    public string AllShortcutsRestored => T("All shortcuts have their default keys.", "לכל הקיצורים חזרו מקשי ברירת המחדל.");

    public string ScopeGlobal => T("Anywhere in Windows", "בכל מקום ב־Windows");

    public string ScopeApplication => T("In FloatingTools", "בתוך FloatingTools");

    public string ShortcutOff => T("Off", "כבוי");

    public string ShortcutNotSet => T("Not set", "לא הוגדר");

    public string ShortcutPressKeys => T("Press keys…", "הקישו מקשים…");

    public string ShortcutName(ShortcutDefinition definition) => _hebrew ? definition.NameHe : definition.NameEn;

    public string PressNewKeys(ShortcutDefinition definition) => T(
        $"Press the new keys for \"{definition.NameEn}\". Esc cancels, Backspace turns it off.",
        $"הקישו את המקשים החדשים עבור „{definition.NameHe}”. Esc מבטל, Backspace מכבה.");

    /// <summary>The registry's answer to a change made here, in this language (the registry itself answers in English for AI Menu).</summary>
    public string? ShortcutResult(ShortcutChangeResult result, ShortcutDefinition definition, string? gesture, bool reset)
    {
        if (result.Status == ShortcutChangeStatus.Unchanged || result.Message.Length == 0) return null;
        if (!_hebrew) return result.Message;
        var other = result.ConflictingId is { } id ? ShortcutCatalog.Find(id)?.NameHe : null;
        return result.Status switch
        {
            ShortcutChangeStatus.Changed when reset => "ברירת המחדל שוחזרה.",
            ShortcutChangeStatus.Changed when gesture is null => $"„{definition.NameHe}” כבוי.",
            ShortcutChangeStatus.Changed => $"„{definition.NameHe}” הוא עכשיו {gesture}.",
            ShortcutChangeStatus.Conflict when reset => $"מקשי ברירת המחדל שלו תפוסים עכשיו על ידי „{other}”. שנו קודם את הקיצור ההוא.",
            ShortcutChangeStatus.Conflict => $"{gesture} כבר משמש את „{other}”.",
            ShortcutChangeStatus.NotCustomizable => $"„{definition.NameHe}” שומר על המקשים שלו.",
            _ => InvalidGesture(result.Message, gesture),
        };
    }

    private static string InvalidGesture(string english, string? gesture) => english switch
    {
        "Press a key together with Ctrl or Alt." => "הקישו מקש יחד עם Ctrl או Alt.",
        "Use Ctrl or Alt (or a function key), so the shortcut never takes a key you type with." =>
            "השתמשו ב־Ctrl או ב־Alt (או במקש פונקציה), כדי שהקיצור לא יתפוס מקש שמקלידים בו.",
        "Ctrl+Alt with a letter, digit or symbol types characters on some keyboards (AltGr)." =>
            "Ctrl+Alt עם אות, ספרה או סימן מקליד תווים בחלק מהמקלדות (AltGr).",
        "This shortcut keeps its keys." => "הקיצור הזה שומר על המקשים שלו.",
        "There is no such shortcut." => "אין קיצור כזה.",
        _ when english.EndsWith(" belongs to Windows.", StringComparison.Ordinal) => $"{gesture} שייך ל־Windows.",
        _ => english,
    };

    /// <summary>Global shortcuts Windows refused (another program holds their keys).</summary>
    public string GlobalShortcutsUnavailable(IReadOnlyList<(string Id, string Gesture)> unavailable)
    {
        var names = unavailable.Select(item => ShortcutCatalog.Find(item.Id) is { } definition
            ? $"{ShortcutName(definition)} ({item.Gesture})"
            : item.Gesture).ToArray();
        return T($"{string.Join(" and ", names)} unavailable — already in use by another app.",
            $"{string.Join(" ו־", names)} לא זמין: אפליקציה אחרת כבר משתמשת במקשים.");
    }
}
