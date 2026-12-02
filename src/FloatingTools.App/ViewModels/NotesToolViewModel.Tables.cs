using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Tables;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Tables in the active note: inserting one, changing its structure and removing it. Each is
/// one document undo step and is saved at once; cell text is edited by the cells' own editors
/// and saved like any text.
/// </summary>
public partial class NotesToolViewModel
{
    /// <summary>A new empty table (a header row and two rows of three columns) at <paramref name="target"/>.</summary>
    public async Task<TableNoteBlock?> InsertTableAsync(
        NotesImageInsertionTarget target,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly || ActiveNote is not { } note) return null;
        var table = NoteTables.Create();
        var result = target switch
        {
            NotesImageInsertionTarget.Text text => _activeNoteEditor.InsertTableIntoText(
                note, text.Block, text.SelectionStart, text.SelectionLength, table, MaximumUndoOperationsPerNote),
            NotesImageInsertionTarget.AfterBlock after => note.Blocks.IndexOf(after.Block) is var index and >= 0
                ? _activeNoteEditor.InsertTableBeforeBlock(
                    note, index + 1 < note.Blocks.Count ? note.Blocks[index + 1] : null, table, MaximumUndoOperationsPerNote)
                : null,
            NotesImageInsertionTarget.Boundary boundary => _activeNoteEditor.InsertTableBeforeBlock(
                note, boundary.Before, table, MaximumUndoOperationsPerNote),
            _ => null
        };
        if (result is null) return null;
        await CommitStructuralEditAsync(note, result.EvictedAssets, cancellationToken);
        return table;
    }

    /// <summary>
    /// A structural change to <paramref name="table"/> (see <see cref="NoteTables"/>): the result
    /// replaces it as one undo step. Returns the table now in the note (the same one when
    /// nothing changed), or null when it is no longer there.
    /// </summary>
    public async Task<TableNoteBlock?> EditTableAsync(
        TableNoteBlock table,
        Func<TableNoteBlock, TableNoteBlock> edit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (IsReadOnly || ActiveNote is not { } note || !note.Blocks.Contains(table)) return null;
        var replacement = edit(table);
        if (ReferenceEquals(replacement, table)) return table;
        if (_activeNoteEditor.ReplaceTable(note, table, replacement, MaximumUndoOperationsPerNote) is not { } evicted) return null;
        await CommitStructuralEditAsync(note, evicted, cancellationToken);
        return replacement;
    }

    /// <summary>Removes the whole table (Ctrl+Z brings it back).</summary>
    public async Task<bool> DeleteTableAsync(TableNoteBlock table, CancellationToken cancellationToken = default)
    {
        if (IsReadOnly || ActiveNote is not { } note) return false;
        if (_activeNoteEditor.DeleteTable(note, table, MaximumUndoOperationsPerNote) is not { } evicted) return false;
        await CommitStructuralEditAsync(note, evicted, cancellationToken);
        return true;
    }

    private async Task CommitStructuralEditAsync(NoteDocument note, string[] evictedAssets, CancellationToken cancellationToken)
    {
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(evictedAssets, cancellationToken);
    }
}
