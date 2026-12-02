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
    public ToolId Tool { get; } = tool;

    public string Name { get; } = name;

    [ObservableProperty] private int _position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveUp))]
    private bool _isFirst;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveDown))]
    private bool _isLast;

    public bool CanMoveUp => !IsFirst;

    public bool CanMoveDown => !IsLast;

    public string AutomationName => $"{Name}, position {Position}";

    partial void OnPositionChanged(int value) => OnPropertyChanged(nameof(AutomationName));
}

/// <summary>
/// Settings → Tool order: the tools in the order the strip, the header arrows and Ctrl+1…9
/// follow. Drag a row, use its arrows, or Alt+Up/Alt+Down on a row; Reset puts the default
/// back. Every change is saved at once and Ctrl+Z (on this page) undoes it.
/// </summary>
public sealed partial class ToolOrderSettingsViewModel : ObservableObject
{
    private readonly ToolOrderService _service;

    [ObservableProperty] private string? _statusMessage;

    public ToolOrderSettingsViewModel(ToolOrderService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        foreach (var tool in _service.Order) Items.Add(new ToolOrderItem(tool, ToolOrder.DisplayName(tool)));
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
            StatusMessage = result.Message;
            return false;
        }

        var after = ToolOrder.IndexOf(_service.Order, tool);
        if (after != before)
            StatusMessage = $"{ToolOrder.DisplayName(tool)} moved to position {after + 1}. Ctrl+Z undoes it.";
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
        StatusMessage = "Default order restored. Ctrl+Z undoes it.";
    }

    private void Refresh()
    {
        var order = _service.Order;
        for (var index = 0; index < order.Count; index++)
        {
            var current = Items.FirstOrDefault(item => item.Tool == order[index]);
            if (current is null) Items.Insert(index, current = new ToolOrderItem(order[index], ToolOrder.DisplayName(order[index])));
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

    public ShortcutDefinition Definition { get; }

    public string Id => Definition.Id;

    public string Name => Definition.NameEn;

    public string ScopeText => Definition.Scope == ShortcutScope.Global ? "Anywhere in Windows" : "In FloatingTools";

    [ObservableProperty] private string _gestureText = string.Empty;

    [ObservableProperty] private bool _isCustomized;

    [ObservableProperty] private bool _isRecording;

    public string AutomationName => $"{Name}: {(GestureText.Length == 0 ? "off" : GestureText)}";

    partial void OnGestureTextChanged(string value) => OnPropertyChanged(nameof(AutomationName));
}

/// <summary>
/// Settings → Keyboard shortcuts: the global and application shortcuts with their keys. Press
/// a row's keys button and then the new keys (Esc cancels, Backspace turns the shortcut off);
/// a combination another shortcut uses is refused and named. Reset puts one shortcut, or all,
/// back to the default. Tool and text shortcuts keep their keys and are listed in the guide.
/// </summary>
public sealed partial class ShortcutSettingsViewModel : ObservableObject
{
    private readonly ShortcutRegistry _registry;

    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _hasCustomizations;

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
        StatusMessage = $"Press the new keys for \"{item.Name}\". Esc cancels, Backspace turns it off.";
        IsStatusError = false;
    }

    public void CancelRecording()
    {
        foreach (var item in Items) item.IsRecording = false;
        ApplicationShortcutRouter.IsRecording = false;
        if (!IsStatusError) StatusMessage = null;
    }

    /// <summary>Assigns keys (null: turn the shortcut off). Returns the registry's answer.</summary>
    public ShortcutChangeResult Assign(ShortcutSettingItem item, ShortcutGesture? gesture)
    {
        var result = _registry.TrySet(item.Id, gesture);
        item.IsRecording = false;
        ApplicationShortcutRouter.IsRecording = false;
        StatusMessage = result.Message.Length == 0 ? null : result.Message;
        IsStatusError = !result.Succeeded;
        return result;
    }

    [RelayCommand]
    private void Reset(ShortcutSettingItem? item)
    {
        if (item is null) return;
        var result = _registry.Reset(item.Id);
        StatusMessage = result.Status == ShortcutChangeStatus.Unchanged ? null : result.Message;
        IsStatusError = !result.Succeeded;
    }

    [RelayCommand]
    private void ResetAll()
    {
        _registry.ResetAll();
        StatusMessage = "All shortcuts have their default keys.";
        IsStatusError = false;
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
