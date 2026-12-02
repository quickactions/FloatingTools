using FloatingTools.App.Models;

namespace FloatingTools.App.Services;

public interface ITranslationHistoryStore
{
    Task<IReadOnlyList<TranslationEntry>> LoadAsync(
        CancellationToken cancellationToken = default);

    Task AddOrUpdateAsync(
        TranslationEntry entry,
        CancellationToken cancellationToken = default);

    void TrimToLimit(int maximumEntries);

    void Clear();

    void Remove(Guid entryId);

    /// <summary>Removes several entries in one write.</summary>
    void RemoveMany(IReadOnlyCollection<Guid> entryIds)
    {
        foreach (var id in entryIds) Remove(id);
    }

    /// <summary>
    /// Puts deleted entries back unchanged (identity, dates, results), in one write where the
    /// store can. Throws <see cref="InvalidOperationException"/> rather than overwrite an entry
    /// with the same identity; on any failure nothing is added.
    /// </summary>
    async Task RestoreAsync(IReadOnlyCollection<TranslationEntry> entries, CancellationToken cancellationToken = default)
    {
        var existing = (await LoadAsync(cancellationToken)).Select(entry => entry.Id).ToHashSet();
        if (entries.Any(entry => existing.Contains(entry.Id)))
            throw new InvalidOperationException("A translation with the same identity exists.");
        var added = new List<Guid>();
        try
        {
            foreach (var entry in entries)
            {
                await AddOrUpdateAsync(entry, cancellationToken);
                added.Add(entry.Id);
            }
        }
        catch
        {
            RemoveMany(added);
            throw;
        }
    }
}
