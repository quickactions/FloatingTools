using System.Windows.Input;
using FloatingTools.App.Services.Selection;

namespace FloatingTools.Tests.Services.Selection;

public sealed class ItemSelectionTests
{
    [Fact]
    public void PlainClick_OpensAndSetsTheAnchor()
    {
        var (selection, items, _) = Create(5);

        Assert.False(selection.HandleClick(items[1], ModifierKeys.None));

        Assert.False(selection.IsSelectionMode);
        Assert.Same(items[1], selection.Anchor);
        Assert.Equal(0, selection.Count);
    }

    [Fact]
    public void CtrlClick_TogglesAndEntersSelectionMode()
    {
        var (selection, items, _) = Create(5);

        Assert.True(selection.HandleClick(items[1], ModifierKeys.Control));
        Assert.True(selection.HandleClick(items[3], ModifierKeys.Control));
        Assert.True(selection.HandleClick(items[1], ModifierKeys.Control));

        Assert.True(selection.IsSelectionMode);
        Assert.Equal([items[3]], selection.SelectedItems);
        Assert.Equal("1 selected", selection.CountText);
        Assert.Equal("Delete 1", selection.DeleteText);
    }

    [Fact]
    public void ShiftClick_SelectsTheRangeFromTheAnchor()
    {
        var (selection, items, _) = Create(6);
        selection.HandleClick(items[1], ModifierKeys.None); // opens item 1: the anchor

        Assert.True(selection.HandleClick(items[4], ModifierKeys.Shift));

        Assert.Equal(items.Skip(1).Take(4), selection.SelectedItems);
        // Shift again replaces the range (anchor stays at 1).
        selection.HandleClick(items[2], ModifierKeys.Shift);
        Assert.Equal(items.Skip(1).Take(2), selection.SelectedItems);
    }

    [Fact]
    public void CtrlShiftClick_AddsTheRange()
    {
        var (selection, items, _) = Create(8);
        selection.HandleClick(items[0], ModifierKeys.Control);
        selection.HandleClick(items[5], ModifierKeys.Control); // anchor 5

        selection.HandleClick(items[7], ModifierKeys.Control | ModifierKeys.Shift);

        Assert.Equal([items[0], items[5], items[6], items[7]], selection.SelectedItems);
    }

    [Fact]
    public void ShiftClick_WithoutAnchor_SelectsJustThatItem()
    {
        var (selection, items, _) = Create(4);

        selection.HandleClick(items[2], ModifierKeys.Shift);

        Assert.Equal([items[2]], selection.SelectedItems);
    }

    [Fact]
    public void PlainClick_WhileSelecting_Toggles()
    {
        var (selection, items, _) = Create(4);
        selection.EnterSelectionModeCommand.Execute(null);

        Assert.True(selection.HandleClick(items[0], ModifierKeys.None));
        Assert.True(items[0].IsSelected);
        Assert.True(selection.HandleClick(items[0], ModifierKeys.None));
        Assert.False(items[0].IsSelected);
    }

    [Fact]
    public void AltClick_IsNotASelection()
    {
        var (selection, items, _) = Create(3);

        Assert.False(selection.HandleClick(items[0], ModifierKeys.Alt));
        Assert.False(selection.HandleClick(items[0], ModifierKeys.Control | ModifierKeys.Alt));
        Assert.Equal(0, selection.Count);
    }

    [Fact]
    public void SelectAll_SelectsOnlyShownItems_AndFilteringDeselectsHiddenOnes()
    {
        var all = Items(6);
        var filter = (Func<Item, bool>)(_ => true);
        var selection = new ItemSelection<Item>(() => all.Where(filter).ToList(), items => Task.FromResult(items.Count), "item", "items");
        selection.SelectAll();
        Assert.Equal(6, selection.Count);

        filter = item => item.Index % 2 == 0;
        selection.Refresh();

        Assert.Equal(3, selection.Count);
        Assert.All(all.Where(item => item.Index % 2 == 1), item => Assert.False(item.IsSelected));
        // Clearing the filter does not bring back the hidden selection.
        filter = _ => true;
        selection.Refresh();
        Assert.Equal(3, selection.Count);
    }

    [Fact]
    public async Task DeleteSelected_DeletesOnlyShownSelectedItems_AsOneCall_AndLeavesSelecting()
    {
        var (selection, items, deleted) = Create(5);
        selection.HandleClick(items[0], ModifierKeys.Control);
        selection.HandleClick(items[2], ModifierKeys.Control);

        var count = await selection.DeleteSelectedAsync();

        Assert.Equal(2, count);
        Assert.Single(deleted);
        Assert.Equal([items[0], items[2]], deleted[0]);
        Assert.False(selection.IsSelectionMode);
        Assert.False(items[0].IsSelected); // a restored item comes back unselected
    }

    [Fact]
    public async Task DeleteSelected_WhenTheToolRefuses_KeepsTheSelection()
    {
        var items = Items(3);
        var selection = new ItemSelection<Item>(() => items, _ => Task.FromResult(0), "item", "items");
        selection.HandleClick(items[1], ModifierKeys.Control);

        Assert.Equal(0, await selection.DeleteSelectedAsync());

        Assert.True(selection.IsSelectionMode);
        Assert.True(items[1].IsSelected);
    }

    [Fact]
    public async Task DeleteSelected_WithNothingSelected_DoesNothing()
    {
        var (selection, _, deleted) = Create(3);
        selection.EnterSelectionModeCommand.Execute(null);

        Assert.False(selection.DeleteSelectedCommand.CanExecute(null));
        Assert.Equal(0, await selection.DeleteSelectedAsync());
        Assert.Empty(deleted);
    }

    [Fact]
    public void Exit_ClearsEverything()
    {
        var (selection, items, _) = Create(3);
        selection.SelectAll();

        selection.ExitCommand.Execute(null);

        Assert.False(selection.IsSelectionMode);
        Assert.All(items, item => Assert.False(item.IsSelected));
        Assert.Null(selection.Anchor);
    }

    [Fact]
    public void Clear_KeepsSelectionMode()
    {
        var (selection, items, _) = Create(3);
        selection.SelectAll();

        selection.ClearCommand.Execute(null);

        Assert.True(selection.IsSelectionMode);
        Assert.Equal(0, selection.Count);
        Assert.Equal("Select items", selection.CountText);
    }

    [Fact]
    public void Refresh_TracksRebuiltRowsThatKeptTheirState()
    {
        var items = Items(3);
        var selection = new ItemSelection<Item>(() => items, list => Task.FromResult(list.Count), "item", "items");
        selection.HandleClick(items[1], ModifierKeys.Control);

        // The list is rebuilt with new row objects; the tool carried the state over by id.
        var rebuilt = Items(3);
        rebuilt[1].IsSelected = true;
        items = rebuilt;
        selection.Refresh();

        Assert.Equal([rebuilt[1]], selection.SelectedItems);
        Assert.Equal(1, selection.Count);
    }

    private static (ItemSelection<Item> Selection, List<Item> Items, List<IReadOnlyList<Item>> Deleted) Create(int count)
    {
        var items = Items(count);
        var deleted = new List<IReadOnlyList<Item>>();
        var selection = new ItemSelection<Item>(
            () => items,
            list =>
            {
                deleted.Add(list);
                return Task.FromResult(list.Count);
            },
            "item", "items");
        return (selection, items, deleted);
    }

    private static List<Item> Items(int count) => Enumerable.Range(0, count).Select(index => new Item(index)).ToList();

    private sealed class Item(int index) : ISelectableItem
    {
        public int Index { get; } = index;

        public bool IsSelected { get; set; }

        public override string ToString() => $"Item {Index}";
    }
}
