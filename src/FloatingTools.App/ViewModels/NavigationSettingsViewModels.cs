using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Shortcuts;

namespace FloatingTools.App.ViewModels;

/// <summary>One tool in the Settings order list.</summary>
public sealed partial class ToolOrderItem(ToolId tool, string name) : ObservableObject
{
    private SettingsStrings _text = SettingsStrings.English;

    public ToolId Tool { get; } = tool;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    private string _name = name;

    [ObservableProperty] private int _position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveUp))]
    private bool _isFirst;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveDown))]
    private bool _isLast;

    public bool CanMoveUp => !IsFirst;

    public bool CanMoveDown => !IsLast;

    public string AutomationName => _text.ToolPosition(Tool, Position);

    partial void OnPositionChanged(int value) => OnPropertyChanged(nameof(AutomationName));

    internal void UseText(SettingsStrings text)
    {
        _text = text;
        Name = text.ToolName(Tool);
        OnPropertyChanged(nameof(AutomationName));
    }
}

/// <summary>
/// Settings → Tool order: the tools in the order the strip, the header arrows and Ctrl+1…9
/// follow. Drag a row, use its arrows, or Alt+Up/Alt+Down on a row; Reset puts the default
/// back. Every change is saved at once and Ctrl+Z (on this page) undoes it.
/// </summary>
public sealed partial class ToolOrderSettingsViewModel : ObservableObject, ISettingsText
{
    private readonly ToolOrderService _service;
    private SettingsStrings _text = SettingsStrings.English;
    private Func<SettingsStrings, string?>? _status;

    [ObservableProperty] private string? _statusMessage;

    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        foreach (var item in Items) item.UseText(_text);
        StatusMessage = _status?.Invoke(_text);
    }

    // The status is kept as words to say, so a language change says it again in the new language.
    private void Say(Func<SettingsStrings, string?>? status)
    {
        _status = status;
        StatusMessage = status?.Invoke(_text);
    }

    public ToolOrderSettingsViewModel(ToolOrderService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        foreach (var tool in _service.Order) Items.Add(new ToolOrderItem(tool, _text.ToolName(tool)));
        Refresh();
        _service.Changed += (_, _) => Refresh();
    }

    public ObservableCollection<ToolOrderItem> Items { get; } = [];

    public bool IsDefault => _service.IsDefault;

    public bool CanReset => !_service.IsDefault;

    public ToolOrderItem? Find(ToolId tool) => Items.FirstOrDefault(item => item.Tool == tool);

    /// <summary>Moves a tool to a 0-based position (a drop, or the keyboard).</summary>
    public bool MoveTo(ToolId tool, int index)
    {
        var before = ToolOrder.IndexOf(_service.Order, tool);
        var result = _service.Move(tool, index);
        if (!result.Succeeded)
        {
            var message = result.Message;
            Say(_ => message);
            return false;
        }

        var after = ToolOrder.IndexOf(_service.Order, tool);
        if (after != before)
            Say(text => text.ToolMoved(tool, after + 1));
        return after != before;
    }

    [RelayCommand]
    private void MoveUp(ToolOrderItem? item)
    {
        if (item is not null) MoveTo(item.Tool, item.Position - 2);
    }

    [RelayCommand]
    private void MoveDown(ToolOrderItem? item)
    {
        if (item is not null) MoveTo(item.Tool, item.Position);
    }

    [RelayCommand]
    private void ResetToDefault()
    {
        if (_service.IsDefault) return;
        _service.ResetToDefault();
        Say(text => text.DefaultOrderRestored);
    }

    private void Refresh()
    {
        var order = _service.Order;
        for (var index = 0; index < order.Count; index++)
        {
            var current = Items.FirstOrDefault(item => item.Tool == order[index]);
            if (current is null) Items.Insert(index, current = new ToolOrderItem(order[index], _text.ToolName(order[index])));
            var at = Items.IndexOf(current);
            if (at != index) Items.Move(at, index);
        }

        for (var index = 0; index < Items.Count; index++)
        {
            Items[index].Position = index + 1;
            Items[index].IsFirst = index == 0;
            Items[index].IsLast = index == Items.Count - 1;
        }

        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(CanReset));
    }
}

/// <summary>One changeable shortcut in Settings.</summary>
public sealed partial class ShortcutSettingItem : ObservableObject
{
    public ShortcutSettingItem(ShortcutDefinition definition)
    {
        Definition = definition;
    }

    private SettingsStrings _text = SettingsStrings.English;

    public ShortcutDefinition Definition { get; }

    public string Id => Definition.Id;

    public string Name => _text.ShortcutName(Definition);

    public string ScopeText => Definition.Scope == ShortcutScope.Global ? _text.ScopeGlobal : _text.ScopeApplication;

    internal void UseText(SettingsStrings text)
    {
        _text = text;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ScopeText));
        OnPropertyChanged(nameof(AutomationName));
        OnKeysLabelChanged();
    }

    /// <summary>
    /// What the keys button says: the keys; "Not set" for a shortcut that never had any;
    /// "Off" for one the user turned off.
    /// </summary>
    public string KeysLabel => IsRecording ? _text.ShortcutPressKeys
        : GestureText.Length > 0 ? GestureText
        : IsCustomized ? _text.ShortcutOff : _text.ShortcutNotSet;

    /// <summary>Keys read left to right in both languages; words follow their language.</summary>
    public System.Windows.FlowDirection KeysFlowDirection => !IsRecording && GestureText.Length > 0
        ? System.Windows.FlowDirection.LeftToRight
        : _text.FlowDirection;

    private void OnKeysLabelChanged()
    {
        OnPropertyChanged(nameof(KeysLabel));
        OnPropertyChanged(nameof(KeysFlowDirection));
    }

    [ObservableProperty] private string _gestureText = string.Empty;

    [ObservableProperty] private bool _isCustomized;

    [ObservableProperty] private bool _isRecording;

    public string AutomationName => $"{Name}: {(IsRecording ? _text.ShortcutPressKeys : KeysLabel)}";

    partial void OnGestureTextChanged(string value) => OnShownStateChanged();

    partial void OnIsCustomizedChanged(bool value) => OnShownStateChanged();

    partial void OnIsRecordingChanged(bool value) => OnShownStateChanged();

    private void OnShownStateChanged()
    {
        OnKeysLabelChanged();
        OnPropertyChanged(nameof(AutomationName));
    }
}

/// <summary>
/// Settings → Keyboard shortcuts: the global and application shortcuts with their keys. Press
/// a row's keys button and then the new keys (Esc cancels, Backspace turns the shortcut off);
/// a combination another shortcut uses is refused and named. Reset puts one shortcut, or all,
/// back to the default. Tool and text shortcuts keep their keys and are listed in the guide.
/// </summary>
public sealed partial class ShortcutSettingsViewModel : ObservableObject, ISettingsText
{
    private readonly ShortcutRegistry _registry;

    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _hasCustomizations;

    private SettingsStrings _text = SettingsStrings.English;
    private Func<SettingsStrings, string?>? _status;

    public void UseText(SettingsStrings text)
    {
        _text = text ?? SettingsStrings.English;
        foreach (var item in Items) item.UseText(_text);
        StatusMessage = _status?.Invoke(_text);
    }

    // The status is kept as words to say, so a language change says it again in the new language.
    private void Say(Func<SettingsStrings, string?>? status, bool error)
    {
        _status = status;
        StatusMessage = status?.Invoke(_text);
        IsStatusError = error;
    }

    public ShortcutSettingsViewModel(ShortcutRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        foreach (var definition in registry.Definitions.Where(definition => definition.IsCustomizable))
            Items.Add(new ShortcutSettingItem(definition));
        Refresh();
        _registry.Changed += (_, _) => Refresh();
    }

    public ObservableCollection<ShortcutSettingItem> Items { get; } = [];

    public ShortcutRegistry Registry => _registry;

    /// <summary>Opens the shortcut guide (the panel connects it).</summary>
    public Action? ShowGuide { get; set; }

    public ShortcutSettingItem? Recording => Items.FirstOrDefault(item => item.IsRecording);

    public void BeginRecording(ShortcutSettingItem item)
    {
        foreach (var other in Items) other.IsRecording = false;
        item.IsRecording = true;
        ApplicationShortcutRouter.IsRecording = true;
        var definition = item.Definition;
        Say(text => text.PressNewKeys(definition), error: false);
    }

    public void CancelRecording()
    {
        foreach (var item in Items) item.IsRecording = false;
        ApplicationShortcutRouter.IsRecording = false;
        if (!IsStatusError) Say(null, error: false);
    }

    /// <summary>Assigns keys (null: turn the shortcut off). Returns the registry's answer.</summary>
    public ShortcutChangeResult Assign(ShortcutSettingItem item, ShortcutGesture? gesture)
    {
        var result = _registry.TrySet(item.Id, gesture);
        item.IsRecording = false;
        ApplicationShortcutRouter.IsRecording = false;
        var definition = item.Definition;
        var keys = gesture?.ToString();
        Say(result.Message.Length == 0 ? null : text => text.ShortcutResult(result, definition, keys, reset: false), !result.Succeeded);
        return result;
    }

    [RelayCommand]
    private void Reset(ShortcutSettingItem? item)
    {
        if (item is null) return;
        var result = _registry.Reset(item.Id);
        var definition = item.Definition;
        Say(result.Status == ShortcutChangeStatus.Unchanged ? null : text => text.ShortcutResult(result, definition, null, reset: true), !result.Succeeded);
    }

    [RelayCommand]
    private void ResetAll()
    {
        _registry.ResetAll();
        Say(text => text.AllShortcutsRestored, error: false);
    }

    [RelayCommand]
    private void OpenGuide() => ShowGuide?.Invoke();

    private void Refresh()
    {
        foreach (var item in Items)
        {
            item.GestureText = _registry.DisplayText(item.Id);
            item.IsCustomized = _registry.IsCustomized(item.Id);
        }

        HasCustomizations = Items.Any(item => item.IsCustomized);
    }
}
