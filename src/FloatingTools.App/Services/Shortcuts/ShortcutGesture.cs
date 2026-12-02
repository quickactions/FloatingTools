using System.Windows.Input;

namespace FloatingTools.App.Services.Shortcuts;

/// <summary>
/// A key with its modifiers. Keys are virtual keys, so a gesture is the same physical keys on
/// the Hebrew and English layouts (Alt+Q is the key labelled Q and "/" on a Hebrew keyboard).
/// </summary>
public readonly record struct ShortcutGesture(Key Key, ModifierKeys Modifiers)
{
    private const ModifierKeys Supported = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;

    /// <summary>The gesture a key press makes (Alt combinations arrive as <see cref="Key.System"/>).</summary>
    public static ShortcutGesture FromKeyEvent(KeyEventArgs e, ModifierKeys modifiers) =>
        new(RealKey(e), modifiers & Supported);

    public static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key
    };

    public bool IsModifierKeyOnly => Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.System;

    public bool IsFunctionKey => Key is >= Key.F1 and <= Key.F24;

    public bool HasControlOrAlt => (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;

    public int ModifierCount =>
        ((Modifiers & ModifierKeys.Control) != 0 ? 1 : 0)
        + ((Modifiers & ModifierKeys.Alt) != 0 ? 1 : 0)
        + ((Modifiers & ModifierKeys.Shift) != 0 ? 1 : 0);

    /// <summary>A letter, digit or punctuation key: with Ctrl+Alt it may be AltGr typing a character.</summary>
    public bool IsCharacterKey => Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9
        or >= Key.Oem1 and <= Key.OemBackslash or Key.Space;

    public override string ToString()
    {
        var parts = new List<string>(4);
        if ((Modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((Modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (char)('0' + (key - Key.NumPad0)),
        Key.OemPlus => "Plus",
        Key.OemMinus => "Minus",
        Key.Add => "Num Plus",
        Key.Subtract => "Num Minus",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.Escape => "Esc",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.Delete => "Delete",
        Key.OemComma => "Comma",
        Key.OemPeriod => "Period",
        Key.OemQuestion => "Slash",
        Key.Oem1 => "Semicolon",
        Key.OemQuotes => "Quote",
        Key.OemOpenBrackets => "[",
        Key.Oem6 => "]",
        Key.Oem3 => "`",
        Key.Oem5 => "\\",
        _ => key.ToString()
    };

    /// <summary>Parses "Ctrl+Alt+H", "Alt+PageDown", "F1", "Ctrl+Plus". Returns false for anything else.</summary>
    public static bool TryParse(string? text, out ShortcutGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        // "Ctrl++" splits into empty parts: the last key is Plus.
        if (text.EndsWith("++", StringComparison.Ordinal))
            parts = [.. text[..^2].Split('+', StringSplitOptions.TrimEntries), "Plus"];
        var modifiers = ModifierKeys.None;
        for (var index = 0; index < parts.Length - 1; index++)
        {
            switch (parts[index].ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                default: return false;
            }
        }

        if (!TryParseKey(parts[^1], out var key)) return false;
        gesture = new ShortcutGesture(key, modifiers);
        return !gesture.IsModifierKeyOnly;
    }

    private static bool TryParseKey(string name, out Key key)
    {
        key = Key.None;
        if (name.Length == 0) return false;
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) { key = Key.D0 + (name[0] - '0'); return true; }
        if (name.StartsWith("Num ", StringComparison.OrdinalIgnoreCase) && name.Length == 5 && char.IsAsciiDigit(name[4]))
        {
            key = Key.NumPad0 + (name[4] - '0');
            return true;
        }

        key = name.ToLowerInvariant() switch
        {
            "plus" => Key.OemPlus,
            "num plus" => Key.Add,
            "num minus" => Key.Subtract,
            "minus" => Key.OemMinus,
            "esc" or "escape" => Key.Escape,
            "enter" or "return" => Key.Return,
            "backspace" => Key.Back,
            "del" or "delete" => Key.Delete,
            "pageup" or "pgup" => Key.PageUp,
            "pagedown" or "pgdn" => Key.PageDown,
            "comma" => Key.OemComma,
            "period" => Key.OemPeriod,
            "slash" => Key.OemQuestion,
            "semicolon" => Key.Oem1,
            "quote" => Key.OemQuotes,
            "[" => Key.OemOpenBrackets,
            "]" => Key.Oem6,
            "`" => Key.Oem3,
            "\\" => Key.Oem5,
            _ => Key.None
        };
        if (key != Key.None) return true;
        return Enum.TryParse(name, ignoreCase: true, out key) && Enum.IsDefined(key) && !int.TryParse(name, out _);
    }
}
