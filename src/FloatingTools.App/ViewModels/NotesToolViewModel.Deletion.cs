using System.Diagnostics;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Selection;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Deleting notes so that Undo brings them back whole. A deleted note leaves the saved list at
/// once (the file on disk no longer has it), but the note itself is kept in memory with its
/// text, formatting, images, PDFs, formulas, tables, dates and document undo history, and its
/// files stay on disk while the deletion can still be undone. Undo puts it back at its place and
/// saves; only after that save is the restore reported. When the deletion becomes final
/// (pushed out of the history, or the app exits), its files are deleted unless something else
/// uses them. Deleting several notes is one action.
/// </summary>
public partial class NotesToolViewModel
{
    private readonly HashSet<NoteDocument> _retainedDeletedNotes = new(ReferenceEqualityComparer.Instance);
    private ItemSelection<NoteDocument>? _noteSelection;

    /// <summary>
    /// The overview list's selection (Ctrl+Click, Shift+Click, Select). It covers the notes the
    /// list shows: a search that hides a note deselects it; closing the overview ends selecting.
    /// </summary>
    public ItemSelection<NoteDocument> NoteSelection => _noteSelection ??= CreateNoteSelection();

    private ItemSelection<NoteDocument> CreateNoteSelection()
    {
        var selection = new ItemSelection<NoteDocument>(
            () => FilteredNotes, items => DeleteNotesAsync(items), "note", "notes");
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(FilteredNotes)) selection.Refresh();
            else if (args.PropertyName is nameof(IsMenuOpen) && !IsMenuOpen && selection.IsSelectionMode) selection.Exit();
        };
        Notes.CollectionChanged += (_, _) => selection.Refresh();
        return selection;
    }

    /// <summary>The shared item history; without one (tests, tools) a deletion is final at once.</summary>
    public ApplicationHistory? History { get; set; }

    /// <summary>Deleted notes kept for Undo (their files are counted as in use).</summary>
    internal IReadOnlyCollection<NoteDocument> RetainedDeletedNotes => _retainedDeletedNotes;

    /// <summary>
    /// Deletes saved notes as one undoable action. Temporary notes are skipped. Returns how many
    /// were deleted (0 when nothing could be: read-only notes, or the save failed, in which case
    /// nothing changed).
    /// </summary>
    public async Task<int> DeleteNotesAsync(IEnumerable<NoteDocument?> notes)
    {
        if (IsReadOnly || HasLoadFailure) return 0;
        var activeBefore = ActiveNote;
        IReadOnlyList<RemovedNote> removed;
        try
        {
            removed = await _collection.RemoveNotesAsync(notes);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools: deleting notes failed: {exception}");
            History?.ReportFailure(HistoryContext.Notes, "Could not delete: the notes could not be saved. Nothing was deleted.");
            return 0;
        }

        if (removed.Count == 0) return 0;
        foreach (var item in removed) _retainedDeletedNotes.Add(item.Note);
        var deletion = new NotesDeletion(removed,
            activeBefore is not null && removed.Any(item => ReferenceEquals(item.Note, activeBefore)) ? activeBefore : null);
        var action = new ReversibleAction(
            HistoryContext.Notes,
            ReversibleAction.Count(removed.Count, "Note", "notes", "deleted"),
            () => RestoreDeletedNotesAsync(deletion),
            () => DeleteNotesAgainAsync(deletion),
            () => FinishDeletedNotesAsync(deletion));
        if (History is { } history) history.Record(action);
        else await action.ReleaseAsync();
        return removed.Count;
    }

    private async Task<HistoryResult> RestoreDeletedNotesAsync(NotesDeletion deletion)
    {
        if (IsReadOnly || HasLoadFailure) return HistoryResult.Failed("Notes cannot be changed now. Nothing was restored.");
        var ids = deletion.Removed.Select(item => item.Note.Id).ToHashSet();
        // Never overwrite: a note with the same identity in the list now (it came back another way).
        if (Notes.Any(note => ids.Contains(note.Id) && !deletion.Removed.Any(item => ReferenceEquals(item.Note, note))))
            return HistoryResult.Conflict("A note with the same identity exists. Nothing was restored.");
        try
        {
            await _collection.RestoreNotesAsync(deletion.Removed, deletion.ActiveNote);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools: restoring notes failed: {exception}");
            return HistoryResult.Failed("Could not restore: the notes could not be saved. Nothing was restored.");
        }

        foreach (var item in deletion.Removed) _retainedDeletedNotes.Remove(item.Note);
        OnPropertyChanged(nameof(FilteredNotes));
        return HistoryResult.Done(ReversibleAction.Count(deletion.Removed.Count, "Note", "notes", "restored"));
    }

    private async Task<HistoryResult> DeleteNotesAgainAsync(NotesDeletion deletion)
    {
        if (IsReadOnly || HasLoadFailure) return HistoryResult.Failed("Notes cannot be changed now.");
        var present = deletion.Removed.Select(item => item.Note).Where(Notes.Contains).ToList();
        if (present.Count == 0) return HistoryResult.Failed("Those notes are no longer in the list.");
        var activeBefore = ActiveNote;
        try
        {
            deletion.Removed = await _collection.RemoveNotesAsync(present);
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"FloatingTools: deleting notes again failed: {exception}");
            return HistoryResult.Failed("Could not delete: the notes could not be saved. Nothing was deleted.");
        }

        deletion.ActiveNote = activeBefore is not null && present.Contains(activeBefore) ? activeBefore : null;
        foreach (var item in deletion.Removed) _retainedDeletedNotes.Add(item.Note);
        return HistoryResult.Done(ReversibleAction.Count(deletion.Removed.Count, "Note", "notes", "deleted"));
    }

    private Task FinishDeletedNotesAsync(NotesDeletion deletion)
    {
        var notes = deletion.Removed.Select(item => item.Note).Where(note => !Notes.Contains(note)).ToList();
        foreach (var note in notes) _retainedDeletedNotes.Remove(note);
        return notes.Count == 0 ? Task.CompletedTask : _collection.FinishRemovedNotesAsync(notes);
    }

    private IEnumerable<string> RetainedDeletedAssetNames() =>
        _retainedDeletedNotes.SelectMany(_activeNoteEditor.GetAssetNames);

    private sealed class NotesDeletion(IReadOnlyList<RemovedNote> removed, NoteDocument? activeNote)
    {
        public IReadOnlyList<RemovedNote> Removed { get; set; } = removed;

        /// <summary>The deleted note that was open, to open again on Undo.</summary>
        public NoteDocument? ActiveNote { get; set; } = activeNote;
    }
}
