using System.Diagnostics;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Selection;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Deleting translation history entries (one, several, or all of them with Clear history) as
/// one undoable action. Undo writes the entries back unchanged (identity, date, source,
/// results), so they return to their places in the date-ordered history. A restore that would
/// overwrite an entry, or push the history past its limit (which would silently drop the
/// oldest entries), is refused with nothing changed.
/// </summary>
public partial class TranslationToolViewModel
{
    private ItemSelection<TranslationEntryViewModel>? _historySelection;

    /// <summary>The history's selection (Ctrl+Click, Shift+Click on an entry, or Select in the menu).</summary>
    public ItemSelection<TranslationEntryViewModel> HistorySelection
    {
        get
        {
            if (_historySelection is not null) return _historySelection;
            _historySelection = new ItemSelection<TranslationEntryViewModel>(
                () => Items, items => Task.FromResult(DeleteEntries(items)), "translation", "translations");
            Items.CollectionChanged += (_, _) => _historySelection.Refresh();
            return _historySelection;
        }
    }

    /// <summary>The menu's "Select translations": closes the menu and starts selecting.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void BeginHistorySelection()
    {
        IsAppMenuOpen = false;
        HistorySelection.EnterSelectionModeCommand.Execute(null);
    }

    /// <summary>The shared item history; without one a deletion is final at once.</summary>
    public ApplicationHistory? History { get; set; }

    /// <summary>Deletes entries as one action. Returns how many were deleted (0 if the store could not be written: nothing changed).</summary>
    public int DeleteEntries(IEnumerable<TranslationEntryViewModel?> entries, bool clearingAll = false)
    {
        var targets = entries.OfType<TranslationEntryViewModel>().Where(Items.Contains).Distinct().ToList();
        if (targets.Count == 0) return 0;
        var removed = targets.Select(entry => entry.Entry).ToList();
        try
        {
            if (targets.Count == Items.Count) _historyStore.Clear();
            else _historyStore.RemoveMany(removed.Select(entry => entry.Id).ToArray());
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools: deleting translations failed: {exception}");
            ErrorMessage = targets.Count == 1 ? "Could not delete this translation." : "Could not delete the translations.";
            return 0;
        }

        var everything = targets.Count == Items.Count;
        foreach (var entry in targets)
        {
            entry.Detach();
            if (ReferenceEquals(ActiveExpandedEntry, entry)) ActiveExpandedEntry = null;
            if (!everything) Items.Remove(entry);
        }

        // Clearing everything is one reset of the feed (the view re-attaches to the latest entry).
        if (everything) Items.Clear();
        ClearHistoryCommand.NotifyCanExecuteChanged();
        var description = clearingAll
            ? "Translation history cleared"
            : ReversibleAction.Count(removed.Count, "Translation", "translations", "deleted");
        var action = new ReversibleAction(
            HistoryContext.Translation,
            description,
            () => RestoreEntriesAsync(removed),
            () => Task.FromResult(DeleteEntriesAgain(removed)));
        History?.Record(action);
        return removed.Count;
    }

    private async Task<HistoryResult> RestoreEntriesAsync(IReadOnlyList<TranslationEntry> removed)
    {
        if (Items.Any(item => removed.Any(entry => entry.Id == item.Entry.Id)))
            return HistoryResult.Conflict("A translation with the same identity exists. Nothing was restored.");
        var limit = HistoryLimitOptions.Normalize(_appSettings.HistoryLimit);
        if (Items.Count + removed.Count > limit)
            return HistoryResult.Conflict(
                $"The history would pass its limit of {limit}, and the oldest entries would be lost. Nothing was restored.");
        try
        {
            await _historyStore.RestoreAsync(removed);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools: restoring translations failed: {exception}");
            return exception is InvalidOperationException
                ? HistoryResult.Conflict("A translation with the same identity exists. Nothing was restored.")
                : HistoryResult.Failed("Could not restore: the history could not be saved. Nothing was restored.");
        }

        foreach (var entry in removed.OrderBy(entry => entry.CreatedAt))
        {
            // The history is ordered oldest first, by date: the entry goes back to its place.
            var index = 0;
            while (index < Items.Count && Items[index].Entry.CreatedAt <= entry.CreatedAt) index++;
            Items.Insert(index, CreateEntryViewModel(entry));
        }

        ErrorMessage = null;
        ClearHistoryCommand.NotifyCanExecuteChanged();
        return HistoryResult.Done(ReversibleAction.Count(removed.Count, "Translation", "translations", "restored"));
    }

    private HistoryResult DeleteEntriesAgain(IReadOnlyList<TranslationEntry> removed)
    {
        var ids = removed.Select(entry => entry.Id).ToHashSet();
        var present = Items.Where(item => ids.Contains(item.Entry.Id)).ToList();
        if (present.Count == 0) return HistoryResult.Failed("Those translations are no longer in the history.");
        try
        {
            _historyStore.RemoveMany(ids);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools: deleting translations again failed: {exception}");
            return HistoryResult.Failed("Could not delete: the history could not be saved. Nothing was deleted.");
        }

        foreach (var entry in present)
        {
            entry.Detach();
            if (ReferenceEquals(ActiveExpandedEntry, entry)) ActiveExpandedEntry = null;
            Items.Remove(entry);
        }

        ClearHistoryCommand.NotifyCanExecuteChanged();
        return HistoryResult.Done(ReversibleAction.Count(present.Count, "Translation", "translations", "deleted"));
    }
}
