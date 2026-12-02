using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FloatingTools.App.Services.Selection;

/// <summary>An item a list can select (a note, a chat, a translation).</summary>
public interface ISelectableItem
{
    bool IsSelected { get; set; }
}

/// <summary>
/// The selection of one list, without its item type: what the selection bar, the row and list
/// behaviours and tests talk to.
/// </summary>
public interface IItemSelection : INotifyPropertyChanged
{
    bool IsSelectionMode { get; }

    int Count { get; }

    bool HasSelection { get; }

    string CountText { get; }

    string DeleteText { get; }

    string ItemsName { get; }

    IRelayCommand EnterSelectionModeCommand { get; }

    IRelayCommand SelectAllCommand { get; }

    IRelayCommand ClearCommand { get; }

    IRelayCommand ExitCommand { get; }

    IAsyncRelayCommand DeleteSelectedCommand { get; }

    /// <summary>A click on a row: true when the selection took it (the row must not open).</summary>
    bool HandleClick(object? item, ModifierKeys modifiers);

    /// <summary>Space or Enter on a focused row while selecting: toggles it.</summary>
    bool Toggle(object? item);

    void SelectAll();

    void Exit();

    Task<int> DeleteSelectedAsync();
}

/// <summary>
/// The selection of one list. Only items the list shows can be selected: a filter that hides an
/// item deselects it (<see cref="Refresh"/>), so "Delete selected" never reaches what is not on
/// screen. Ctrl+Click toggles, Shift+Click selects the range from the last clicked item (Ctrl+Shift
/// adds it), a plain click toggles while selecting and opens the item otherwise. Deleting goes
/// through the tool's own reversible path as one action.
/// </summary>
public sealed partial class ItemSelection<T> : ObservableObject, IItemSelection
    where T : class, ISelectableItem
{
    private readonly Func<IReadOnlyList<T>> _visibleItems;
    private readonly Func<IReadOnlyList<T>, Task<int>> _delete;
    private readonly string _singular;
    private readonly string _plural;
    private HashSet<T> _tracked = new(ReferenceEqualityComparer.Instance);
    private T? _anchor;
    private bool _deleting;

    [ObservableProperty] private bool _isSelectionMode;
    [ObservableProperty] private int _count;

    public ItemSelection(
        Func<IReadOnlyList<T>> visibleItems,
        Func<IReadOnlyList<T>, Task<int>> delete,
        string singular,
        string plural)
    {
        _visibleItems = visibleItems ?? throw new ArgumentNullException(nameof(visibleItems));
        _delete = delete ?? throw new ArgumentNullException(nameof(delete));
        _singular = singular;
        _plural = plural;
    }

    public bool HasSelection => Count > 0;

    public string ItemsName => _plural;

    public string CountText => Count == 0 ? $"Select {_plural}" : $"{Count} selected";

    public string DeleteText => Count == 0 ? "Delete" : $"Delete {Count}";

    /// <summary>The selected items the list shows, in its order.</summary>
    public IReadOnlyList<T> SelectedItems => _visibleItems().Where(item => item.IsSelected).ToList();

    public T? Anchor => _anchor;

    IRelayCommand IItemSelection.EnterSelectionModeCommand => EnterSelectionModeCommand;
    IRelayCommand IItemSelection.SelectAllCommand => SelectAllCommand;
    IRelayCommand IItemSelection.ClearCommand => ClearCommand;
    IRelayCommand IItemSelection.ExitCommand => ExitCommand;
    IAsyncRelayCommand IItemSelection.DeleteSelectedCommand => DeleteSelectedCommand;

    [RelayCommand]
    private void EnterSelectionMode() => IsSelectionMode = true;

    [RelayCommand]
    public void SelectAll()
    {
        foreach (var item in _visibleItems()) Select(item, true);
        IsSelectionMode = true;
        Update();
    }

    [RelayCommand]
    public void Clear()
    {
        foreach (var item in _tracked.ToList()) item.IsSelected = false;
        foreach (var item in _visibleItems()) item.IsSelected = false;
        _tracked.Clear();
        _anchor = null;
        Update();
    }

    [RelayCommand]
    public void Exit()
    {
        Clear();
        IsSelectionMode = false;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    public async Task<int> DeleteSelectedAsync()
    {
        if (_deleting) return 0;
        var items = SelectedItems;
        if (items.Count == 0) return 0;
        _deleting = true;
        try
        {
            var deleted = await _delete(items);
            if (deleted > 0)
            {
                // Deleted items come back unselected if they are restored.
                foreach (var item in items) item.IsSelected = false;
                Exit();
            }

            Refresh();
            return deleted;
        }
        finally
        {
            _deleting = false;
        }
    }

    public bool HandleClick(object? item, ModifierKeys modifiers)
    {
        if (item is not T target) return false;
        var control = modifiers.HasFlag(ModifierKeys.Control);
        var shift = modifiers.HasFlag(ModifierKeys.Shift);
        if (modifiers.HasFlag(ModifierKeys.Alt) || modifiers.HasFlag(ModifierKeys.Windows)) return false;
        if (shift)
        {
            SelectRange(target, additive: control);
            return true;
        }

        if (control || IsSelectionMode)
        {
            Toggle(target);
            return true;
        }

        // A plain click opens the item; it is where a later Shift+Click starts.
        _anchor = target;
        return false;
    }

    public bool Toggle(object? item)
    {
        if (item is not T target) return false;
        Select(target, !target.IsSelected);
        _anchor = target;
        IsSelectionMode = true;
        Update();
        return true;
    }

    /// <summary>Selects the shown items from the anchor to <paramref name="item"/>; replaces the selection unless additive.</summary>
    public void SelectRange(T item, bool additive)
    {
        var visible = _visibleItems();
        var end = IndexOf(visible, item);
        if (end < 0) return;
        var start = _anchor is null ? -1 : IndexOf(visible, _anchor);
        if (start < 0)
        {
            start = end;
            _anchor = item;
        }

        if (!additive)
        {
            foreach (var other in visible) Select(other, false);
        }

        for (var index = Math.Min(start, end); index <= Math.Max(start, end); index++) Select(visible[index], true);
        IsSelectionMode = true;
        Update();
    }

    /// <summary>
    /// The list changed (a filter, a deletion, a reload): items it no longer shows are deselected,
    /// and selected items it shows (a rebuilt row keeping its state) are tracked.
    /// </summary>
    public void Refresh()
    {
        var visible = _visibleItems();
        var shown = new HashSet<T>(visible, ReferenceEqualityComparer.Instance);
        foreach (var item in _tracked)
        {
            if (!shown.Contains(item)) item.IsSelected = false;
        }

        _tracked = new HashSet<T>(visible.Where(item => item.IsSelected), ReferenceEqualityComparer.Instance);
        if (_anchor is not null && !shown.Contains(_anchor)) _anchor = null;
        Update();
    }

    private void Select(T item, bool selected)
    {
        item.IsSelected = selected;
        if (selected) _tracked.Add(item);
        else _tracked.Remove(item);
    }

    private void Update()
    {
        Count = _visibleItems().Count(item => item.IsSelected);
    }

    partial void OnCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(DeleteText));
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    private static int IndexOf(IReadOnlyList<T> items, T item)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (ReferenceEquals(items[index], item)) return index;
        }

        return -1;
    }
}
