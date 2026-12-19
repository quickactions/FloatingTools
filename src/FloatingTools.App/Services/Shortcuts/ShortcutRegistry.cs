using System.Windows.Input;

namespace FloatingTools.App.Services.Shortcuts;

public enum ShortcutChangeStatus { Changed, Unchanged, NotCustomizable, Invalid, Conflict }

public sealed record ShortcutChangeResult(ShortcutChangeStatus Status, string Message, string? ConflictingId = null)
{
    public bool Succeeded => Status is ShortcutChangeStatus.Changed or ShortcutChangeStatus.Unchanged;
}

/// <summary>
/// The current keys of every shortcut: the catalog's defaults with the user's changes (saved in
/// settings) applied. Key handling, Settings and the guide all read it, so a change shows
/// everywhere at once.
///
/// Rules for a changed shortcut: an application shortcut needs Ctrl or Alt (or is a function
/// key), so it never takes a key that types text; Ctrl+Alt with a character key is refused for
/// it, because on many layouts that is AltGr typing a character. A global shortcut needs two
/// modifiers (or Ctrl/Alt with a function key), so it cannot take Ctrl+C and the like from
/// every other program. No two shortcuts may share keys, whatever their scope, and the
/// system's own keys (Alt+F4, Alt+Tab, Alt+Space, Alt+Esc, Ctrl+Esc) are never accepted.
/// </summary>
public sealed class ShortcutRegistry
{
    private readonly Dictionary<string, IReadOnlyList<ShortcutGesture>> _overrides = new(StringComparer.Ordinal);

    public ShortcutRegistry(IReadOnlyDictionary<string, string>? saved = null)
    {
        if (saved is null) return;

        // Every saved entry is judged against the other saved entries and the fixed keys only,
        // never against another shortcut's default: a default is what is left when no saved
        // choice uses it. So swapped keys load as they were saved, and a saved key survives a
        // later version that adds it as some shortcut's default. The catalog's order decides
        // between two saved entries with the same keys, whatever order the file has them in.
        foreach (var definition in ShortcutCatalog.All)
        {
            if (!definition.IsCustomizable || !saved.TryGetValue(definition.Id, out var text)) continue;
            if (string.IsNullOrEmpty(text))
            {
                _overrides[definition.Id] = [];
                continue;
            }

            // Keys that no longer pass the rules (or are taken) fall back to the default.
            if (!ShortcutGesture.TryParse(text, out var gesture)
                || Validate(definition, gesture) is not null
                || IsFixed(gesture)
                || _overrides.Values.Any(used => used.Contains(gesture)))
            {
                continue;
            }

            _overrides[definition.Id] = [gesture];
        }

        // An entry that only repeats the default is not a change.
        foreach (var id in _overrides.Keys.Where(id => _overrides[id].SequenceEqual(Defaults(id))).ToArray())
            _overrides.Remove(id);
    }

    private static bool IsFixed(ShortcutGesture gesture) => ShortcutCatalog.All.Any(
        definition => !definition.IsCustomizable && definition.Defaults.Contains(gesture));

    public event EventHandler<string>? Changed;

    public IReadOnlyList<ShortcutDefinition> Definitions => ShortcutCatalog.All;

    public IReadOnlyList<ShortcutGesture> GesturesFor(string id)
    {
        if (_overrides.TryGetValue(id, out var custom)) return custom;
        var defaults = Defaults(id);
        if (_overrides.Count == 0 || ShortcutCatalog.Find(id) is not { IsCustomizable: true }) return defaults;
        // A default the user gave to another shortcut yields to that choice (and comes back
        // when the other shortcut moves off it).
        return [.. defaults.Where(gesture => !_overrides.Values.Any(used => used.Contains(gesture)))];
    }

    public bool IsCustomized(string id) => _overrides.ContainsKey(id);

    public bool IsDisabled(string id) => _overrides.TryGetValue(id, out var custom) && custom.Count == 0;

    /// <summary>The keys shown to the user: "Alt+PageDown", "Ctrl+Y / Ctrl+Shift+Z", or "" when turned off.</summary>
    public string DisplayText(string id)
    {
        var definition = ShortcutCatalog.Find(id);
        if (definition?.GestureText is { } text && !IsCustomized(id)) return text;
        return string.Join(" / ", GesturesFor(id).Select(gesture => gesture.ToString()));
    }

    /// <summary>The application-scope shortcut a key press makes, or null.</summary>
    public string? ResolveApplication(ShortcutGesture gesture)
    {
        foreach (var definition in ShortcutCatalog.All)
        {
            if (definition.Scope != ShortcutScope.Application || !definition.IsCustomizable) continue;
            if (GesturesFor(definition.Id).Contains(gesture)) return definition.Id;
        }

        return null;
    }

    public ShortcutChangeResult TrySet(string id, ShortcutGesture? gesture)
    {
        if (ShortcutCatalog.Find(id) is not { } definition)
            return new(ShortcutChangeStatus.Invalid, "There is no such shortcut.");
        if (!definition.IsCustomizable)
            return new(ShortcutChangeStatus.NotCustomizable, $"\"{definition.NameEn}\" keeps its keys.");

        IReadOnlyList<ShortcutGesture> next;
        if (gesture is not { } value)
        {
            next = [];
        }
        else
        {
            if (Validate(definition, value) is { } invalid) return new(ShortcutChangeStatus.Invalid, invalid);
            if (FindConflict(id, value) is { } conflict)
                return new(ShortcutChangeStatus.Conflict,
                    $"{value} is already used by \"{conflict.NameEn}\".", conflict.Id);
            next = [value];
        }

        // Turning off a shortcut whose default another one holds is still a choice to keep.
        var turnsOffHiddenDefault = next.Count == 0 && !_overrides.ContainsKey(id) && Defaults(id).Count > 0;
        if (GesturesFor(id).SequenceEqual(next) && !turnsOffHiddenDefault)
            return new(ShortcutChangeStatus.Unchanged, string.Empty);
        if (Defaults(id).SequenceEqual(next)) _overrides.Remove(id);
        else _overrides[id] = next;
        Changed?.Invoke(this, id);
        return new(ShortcutChangeStatus.Changed, next.Count == 0
            ? $"\"{definition.NameEn}\" is turned off."
            : $"\"{definition.NameEn}\" is now {next[0]}.");
    }

    /// <summary>Gives a shortcut its default keys back, unless another shortcut has taken them since.</summary>
    public ShortcutChangeResult Reset(string id)
    {
        if (!_overrides.ContainsKey(id)) return new(ShortcutChangeStatus.Unchanged, string.Empty);
        foreach (var gesture in Defaults(id))
        {
            if (FindConflict(id, gesture) is { } conflict)
                return new(ShortcutChangeStatus.Conflict,
                    $"Its default {gesture} is now used by \"{conflict.NameEn}\". Change that shortcut first.", conflict.Id);
        }

        _overrides.Remove(id);
        Changed?.Invoke(this, id);
        return new(ShortcutChangeStatus.Changed, "Default restored.");
    }

    public void ResetAll()
    {
        if (_overrides.Count == 0) return;
        _overrides.Clear();
        Changed?.Invoke(this, string.Empty);
    }

    /// <summary>The user's changes for settings, or null when every shortcut has its default.</summary>
    public Dictionary<string, string>? ToSettings() => _overrides.Count == 0
        ? null
        : _overrides.ToDictionary(pair => pair.Key,
            pair => pair.Value.Count == 0 ? string.Empty : pair.Value[0].ToString(), StringComparer.Ordinal);

    /// <summary>The other shortcut that uses <paramref name="gesture"/>, or null.</summary>
    public ShortcutDefinition? FindConflict(string id, ShortcutGesture gesture)
    {
        foreach (var definition in ShortcutCatalog.All)
        {
            if (definition.Id == id) continue;
            if (GesturesFor(definition.Id).Contains(gesture)) return definition;
        }

        return null;
    }

    /// <summary>Why a gesture cannot be used for the shortcut, or null when it can.</summary>
    public static string? Validate(ShortcutDefinition definition, ShortcutGesture gesture)
    {
        if (gesture.IsModifierKeyOnly) return "Press a key together with Ctrl or Alt.";
        if (IsSystemGesture(gesture)) return $"{gesture} belongs to Windows.";
        switch (definition.Scope)
        {
            case ShortcutScope.Global:
                var enoughModifiers = gesture.ModifierCount >= 2 && gesture.HasControlOrAlt
                    || gesture.IsFunctionKey && gesture.HasControlOrAlt;
                return enoughModifiers ? null
                    : "A global shortcut needs two of Ctrl, Alt and Shift (or Ctrl or Alt with a function key), so other programs keep their keys.";
            case ShortcutScope.Application:
                if (!gesture.HasControlOrAlt && !gesture.IsFunctionKey)
                    return "Use Ctrl or Alt (or a function key), so the shortcut never takes a key you type with.";
                if ((gesture.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == (ModifierKeys.Control | ModifierKeys.Alt)
                    && gesture.IsCharacterKey)
                    return "Ctrl+Alt with a letter, digit or symbol types characters on some keyboards (AltGr).";
                return null;
            default:
                return "This shortcut keeps its keys.";
        }
    }

    private static bool IsSystemGesture(ShortcutGesture gesture) =>
        gesture.Modifiers == ModifierKeys.Alt && gesture.Key is Key.F4 or Key.Tab or Key.Space or Key.Escape
        || gesture.Modifiers == (ModifierKeys.Alt | ModifierKeys.Shift) && gesture.Key == Key.Tab
        || gesture.Modifiers == ModifierKeys.Control && gesture.Key == Key.Escape
        || gesture.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt) && gesture.Key == Key.Delete
        || gesture.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && gesture.Key == Key.Escape;

    private static IReadOnlyList<ShortcutGesture> Defaults(string id) =>
        ShortcutCatalog.Find(id)?.Defaults ?? [];
}
