using System.Windows.Input;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Services.Shortcuts;

/// <summary>
/// Turns key presses in the toolbar and the panel into application shortcuts, using the
/// registry's current keys. Application shortcuts always carry Ctrl or Alt or are function
/// keys (the registry refuses anything else), so typing in a text box is never taken. While a
/// shortcut is being recorded in Settings, nothing is handled here.
/// </summary>
public sealed class ApplicationShortcutRouter
{
    private readonly ShortcutRegistry _registry;
    private readonly FloatingToolbarViewModel _toolbar;

    public ApplicationShortcutRouter(ShortcutRegistry registry, FloatingToolbarViewModel toolbar)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _toolbar = toolbar ?? throw new ArgumentNullException(nameof(toolbar));
    }

    /// <summary>Opens the shortcut guide (the panel shows it).</summary>
    public Action? ShowGuide { get; set; }

    /// <summary>Closes the shortcut guide when it is up; true when it did.</summary>
    public Func<bool>? DismissGuide { get; set; }

    // The press that closed the guide is spent: its repeats must not go on to switch tools.
    private bool _guideDismissedByReturn;

    /// <summary>True while Settings records a new gesture: keys go to the recorder.</summary>
    public static bool IsRecording { get; set; }

    public ShortcutRegistry Registry => _registry;

    public bool TryHandle(KeyEventArgs e)
    {
        if (e.Handled || IsRecording) return false;
        var gesture = ShortcutGesture.FromKeyEvent(e, Keyboard.Modifiers);
        if (gesture.IsModifierKeyOnly) return false;
        if (_registry.ResolveApplication(gesture) is not { } id) return false;
        if (e.IsRepeat && _guideDismissedByReturn && id == ShortcutIds.ReturnToPreviousTool)
        {
            e.Handled = true;
            return true;
        }

        if (!e.IsRepeat) _guideDismissedByReturn = false;
        if (!Execute(id)) return false;
        e.Handled = true;
        return true;
    }

    /// <summary>Runs an application shortcut by id. Returns false for an id this router does not run.</summary>
    public bool Execute(string id)
    {
        switch (id)
        {
            case ShortcutIds.NextTool:
                _toolbar.NextToolCommand.Execute(null);
                return true;
            case ShortcutIds.PreviousTool:
                _toolbar.PreviousToolCommand.Execute(null);
                return true;
            case ShortcutIds.ReturnToPreviousTool:
                // With the guide up, "return" is back to what it covers, on the same tool.
                if (DismissGuide?.Invoke() == true)
                {
                    _guideDismissedByReturn = true;
                    return true;
                }

                _toolbar.ReturnToPreviousToolCommand.Execute(null);
                return true;
            case ShortcutIds.ShortcutGuide when ShowGuide is { } show:
                show();
                return true;
        }

        if (id.StartsWith(ShortcutIds.ToolAtPrefix, StringComparison.Ordinal)
            && int.TryParse(id[ShortcutIds.ToolAtPrefix.Length..], out var position))
        {
            _toolbar.SelectToolAtCommand.Execute(position);
            return true;
        }

        return false;
    }
}
