using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.Notes;

/// <summary>Owns Notes list, menu, rename, and note-lifecycle orchestration.</summary>
public sealed partial class NoteCollectionViewModel : ObservableObject
{
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<NoteDocument?> _activeNote;
    private readonly Func<NoteDocument, Task> _resolveCurrentForLeaving;
    private readonly Action<NoteDocument> _setActive;
    private readonly Action<NoteDocument> _initializeCreatedNote;
    private readonly Action<NoteDocument> _subscribe;
    private readonly Action<NoteDocument> _unsubscribe;
    private readonly Func<NoteDocument, bool> _isMeaningful;
    private readonly Action<NoteDocument> _updateAutomaticTitle;
    private readonly Func<NoteDocument, IEnumerable<string>> _getAssetNames;
    private readonly Func<Guid, IEnumerable<string>> _discardUndoHistory;
    private readonly Func<IEnumerable<string>, Task> _deleteUnreferencedAssets;
    private readonly Func<Task> _saveSnapshot;

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _isMenuOpen;
    [ObservableProperty] private NoteDocument? _renamingNote;
    [ObservableProperty] private string _renameText = string.Empty;

    public NoteCollectionViewModel(
        Func<DateTimeOffset> now,
        Func<NoteDocument?> activeNote,
        Func<NoteDocument, Task> resolveCurrentForLeaving,
        Action<NoteDocument> setActive,
        Action<NoteDocument> initializeCreatedNote,
        Action<NoteDocument> subscribe,
        Action<NoteDocument> unsubscribe,
        Func<NoteDocument, bool> isMeaningful,
        Action<NoteDocument> updateAutomaticTitle,
        Func<NoteDocument, IEnumerable<string>> getAssetNames,
        Func<Guid, IEnumerable<string>> discardUndoHistory,
        Func<IEnumerable<string>, Task> deleteUnreferencedAssets,
        Func<Task> saveSnapshot)
    {
        _now = now;
        _activeNote = activeNote;
        _resolveCurrentForLeaving = resolveCurrentForLeaving;
        _setActive = setActive;
        _initializeCreatedNote = initializeCreatedNote;
        _subscribe = subscribe;
        _unsubscribe = unsubscribe;
        _isMeaningful = isMeaningful;
        _updateAutomaticTitle = updateAutomaticTitle;
        _getAssetNames = getAssetNames;
        _discardUndoHistory = discardUndoHistory;
        _deleteUnreferencedAssets = deleteUnreferencedAssets;
        _saveSnapshot = saveSnapshot;
    }

    public ObservableCollection<NoteDocument> Notes { get; } = [];

    public IReadOnlyList<NoteDocument> FilteredNotes => Notes
        .Where(note => SearchQuery.Trim().Length == 0
            || SearchableText(note).Any(text => text.Contains(SearchQuery.Trim(), StringComparison.OrdinalIgnoreCase)))
        .OrderByDescending(note => note.UpdatedAt)
        .ToArray();

    private static IEnumerable<string> SearchableText(NoteDocument note)
    {
        yield return note.Title;
        foreach (var block in note.Blocks)
        {
            if (block is TextNoteBlock text) yield return text.Text;
            else if (block is FormulaNoteBlock formula) yield return formula.Source;
            else if (block is ImageNoteBlock image) yield return ImageTitlePolicy.GetDisplayTitle(note, image);
            else if (block is DocumentNoteBlock document) yield return document.DisplayName; // its name only, never its content (N9)
            else if (block is TableNoteBlock table)
                foreach (var cell in table.Cells) yield return cell.Text;
        }
    }

    partial void OnSearchQueryChanged(string value) => OnPropertyChanged(nameof(FilteredNotes));

    public void ToggleMenu()
    {
        if (IsMenuOpen) CancelRename();
        IsMenuOpen = !IsMenuOpen;
    }

    /// <param name="authority">A Controller step's authority, asked again right before the note is created; null: the owner's own command.</param>
    public async Task<NoteDocument> NewNoteAsync(ControllerStepAuthority? authority = null)
    {
        var leaving = await LeaveCurrentAsync(authority);
        // Saving the note being left waited: nothing below waits until the note is created and open.
        authority?.ThrowIfRevoked();
        var note = CreateNote(false);
        EnsureSavedMembership(note);
        _setActive(note);
        IsMenuOpen = false;
        if (leaving is not null) await _resolveCurrentForLeaving(leaving);
        await _saveSnapshot();
        return note;
    }

    // Leaves the open note as usual (saves it, or discards a temporary one). For a Controller step a
    // temporary note is not discarded yet, since the step may turn out not to be allowed to go on:
    // it is returned, and discarded by the caller once another note is open.
    private async Task<NoteDocument?> LeaveCurrentAsync(ControllerStepAuthority? authority)
    {
        if (_activeNote() is not { } active) return null;
        if (authority is not null && active.IsTemporary) return active;
        await _resolveCurrentForLeaving(active);
        return null;
    }

    public async Task NewTemporaryNoteAsync()
    {
        if (_activeNote() is { } active) await _resolveCurrentForLeaving(active);
        _setActive(CreateNote(true));
        IsMenuOpen = false;
    }

    public async Task KeepTemporaryNoteAsync()
    {
        if (_activeNote() is not { IsTemporary: true } note || !_isMeaningful(note)) return;
        note.IsTemporary = false;
        _updateAutomaticTitle(note);
        EnsureSavedMembership(note);
        OnPropertyChanged(nameof(FilteredNotes));
        await _saveSnapshot();
    }

    /// <param name="authority">A Controller step's authority, asked again right before the note is selected; null: the owner's own command.</param>
    public async Task SelectNoteAsync(NoteDocument? note, ControllerStepAuthority? authority = null)
    {
        if (note is null || ReferenceEquals(note, _activeNote())) { IsMenuOpen = false; return; }
        var leaving = await LeaveCurrentAsync(authority);
        // Saving the note being left waited: a step that may no longer act, or a note deleted
        // meanwhile, selects nothing.
        authority?.ThrowIfRevoked();
        if (authority is not null && !Notes.Contains(note)) return;
        _setActive(note);
        IsMenuOpen = false;
        if (leaving is not null) await _resolveCurrentForLeaving(leaving);
        await _saveSnapshot();
    }

    public void BeginRename(NoteDocument? note)
    {
        if (note is null) return;
        if (RenamingNote is not null) RenamingNote.IsRenaming = false;
        RenamingNote = note;
        note.IsRenaming = true;
        RenameText = note.Title;
    }

    public async Task SaveRenameAsync()
    {
        if (RenamingNote is null) return;
        var note = RenamingNote;
        if (string.IsNullOrWhiteSpace(RenameText))
        {
            // An emptied name gives the note back its automatic title (nothing to do for one that has it).
            if (!note.HasManualTitle) { CancelRename(); return; }
            note.HasManualTitle = false;
            _updateAutomaticTitle(note);
        }
        else
        {
            var title = RenameText.Trim();
            note.Title = title[..Math.Min(title.Length, NoteTitleGenerator.MaximumManualTitleLength)];
            note.HasManualTitle = true;
        }

        note.IsTitleLocked = false;
        note.UpdatedAt = _now();
        if (!note.IsTemporary) EnsureSavedMembership(note);
        CancelRename();
        OnPropertyChanged(nameof(FilteredNotes));
        await _saveSnapshot();
    }

    public void CancelRename()
    {
        if (RenamingNote is not null) RenamingNote.IsRenaming = false;
        RenamingNote = null;
        RenameText = string.Empty;
    }

    /// <summary>Deletes a note for good (no undo): removed, saved, and its files deleted when nothing else uses them.</summary>
    public async Task DeleteNoteAsync(NoteDocument? note)
    {
        var removed = await RemoveNotesAsync([note]);
        if (removed.Count == 0) return;
        await FinishRemovedNotesAsync(removed.Select(item => item.Note));
    }

    /// <summary>
    /// Makes removed notes' deletion final: their document undo history is dropped and their
    /// files are deleted when no note, undo step or retained deleted note still uses them.
    /// </summary>
    public Task FinishRemovedNotesAsync(IEnumerable<NoteDocument> notes)
    {
        var assets = notes.SelectMany(note => _getAssetNames(note).Concat(_discardUndoHistory(note.Id))).ToArray();
        return _deleteUnreferencedAssets(assets);
    }

    /// <summary>
    /// Takes saved notes out of the list as one step and saves (temporary notes are not
    /// deleted this way). When the open note is among them, the most recently modified
    /// remaining note opens (a new empty note when none remains). Nothing is deleted from disk
    /// but the notes' place in the saved list: their files stay until the deletion is final.
    /// When the save fails, everything is put back and the exception is rethrown.
    /// </summary>
    /// <returns>The removed notes with their positions in the list, in list order.</returns>
    public async Task<IReadOnlyList<RemovedNote>> RemoveNotesAsync(IEnumerable<NoteDocument?> notes)
    {
        var targets = notes.OfType<NoteDocument>()
            .Where(note => !note.IsTemporary && Notes.Contains(note))
            .Distinct()
            .ToList();
        if (targets.Count == 0) return [];

        var removed = targets.Select(note => new RemovedNote(note, Notes.IndexOf(note)))
            .OrderBy(item => item.Index)
            .ToList();
        var previousActive = _activeNote();
        var deletingActive = previousActive is not null && targets.Contains(previousActive);
        for (var index = removed.Count - 1; index >= 0; index--) RemoveFromSavedNotes(removed[index].Note);
        NoteDocument? created = null;
        if (deletingActive)
        {
            var next = Notes.OrderByDescending(item => item.UpdatedAt).FirstOrDefault();
            if (next is null) { next = created = CreateNote(false); EnsureSavedMembership(next); }
            _setActive(next);
        }

        OnPropertyChanged(nameof(FilteredNotes));
        try
        {
            await _saveSnapshot();
        }
        catch
        {
            if (created is not null) RemoveFromSavedNotes(created);
            InsertAtPositions(removed);
            if (deletingActive) _setActive(previousActive!);
            OnPropertyChanged(nameof(FilteredNotes));
            throw;
        }

        return removed;
    }

    /// <summary>
    /// Puts removed notes back at their positions and saves; <paramref name="activate"/> (one of
    /// them) opens again. When the save fails, the notes are taken out again, the note that was
    /// open stays open, and the exception is rethrown: a restore is reported only once saved.
    /// </summary>
    public async Task RestoreNotesAsync(IReadOnlyList<RemovedNote> removed, NoteDocument? activate)
    {
        if (removed.Count == 0) return;
        var previousActive = _activeNote();
        var activating = activate is not null && removed.Any(item => ReferenceEquals(item.Note, activate))
            && !ReferenceEquals(activate, previousActive);
        // The note open now is left the usual way first (an empty note made by the deletion goes).
        if (activating && previousActive is not null) await _resolveCurrentForLeaving(previousActive);
        InsertAtPositions(removed);
        if (activating) _setActive(activate!);
        OnPropertyChanged(nameof(FilteredNotes));
        try
        {
            await _saveSnapshot();
        }
        catch
        {
            foreach (var item in removed) RemoveFromSavedNotes(item.Note);
            if (activating)
            {
                var fallback = previousActive is not null && (previousActive.IsTemporary || Notes.Contains(previousActive))
                    ? previousActive
                    : Notes.OrderByDescending(item => item.UpdatedAt).FirstOrDefault();
                if (fallback is null) { fallback = CreateNote(false); EnsureSavedMembership(fallback); }
                _setActive(fallback);
            }

            OnPropertyChanged(nameof(FilteredNotes));
            throw;
        }
    }

    private void InsertAtPositions(IReadOnlyList<RemovedNote> removed)
    {
        foreach (var item in removed.OrderBy(item => item.Index))
        {
            if (Notes.Contains(item.Note)) continue;
            Notes.Insert(Math.Clamp(item.Index, 0, Notes.Count), item.Note);
            _subscribe(item.Note);
        }
    }

    public void EnsureSavedMembership(NoteDocument note)
    {
        _subscribe(note);
        if (Notes.Contains(note)) return;

        Notes.Add(note);
        OnPropertyChanged(nameof(FilteredNotes));
    }

    public void RemoveFromSavedNotes(NoteDocument note)
    {
        if (!Notes.Remove(note)) return;

        if (!ReferenceEquals(note, _activeNote())) _unsubscribe(note);
        OnPropertyChanged(nameof(FilteredNotes));
    }

    /// <param name="blocks">The note's content (an import); none: the usual empty text block.</param>
    public NoteDocument CreateNote(bool isTemporary, IReadOnlyList<NoteBlock>? blocks = null)
    {
        var now = _now();
        var note = new NoteDocument
        {
            Id = Guid.NewGuid(),
            Title = NoteTitleGenerator.UntitledTitle,
            CreatedAt = now,
            UpdatedAt = now,
            IsTemporary = isTemporary,
            Content = null
        };
        if (blocks is { Count: > 0 })
        {
            foreach (var block in blocks) note.Blocks.Add(block);
        }
        else
        {
            note.Blocks.Add(ActiveNoteEditor.CreateAutomaticTextBlock());
        }

        _initializeCreatedNote(note);
        return note;
    }

    /// <summary>
    /// N8: one new note holding imported content, opened as the current note and saved like
    /// any other. Its title is automatic (its first heading or line), unless the import had
    /// nothing to show: then <paramref name="emptyTitle"/> (the file's name), as a manual title.
    /// </summary>
    /// <param name="authority">A Controller step's authority, asked again right before the note is created; null: the owner's own command.</param>
    public async Task<NoteDocument> AddImportedNoteAsync(IReadOnlyList<NoteBlock> blocks, string emptyTitle, ControllerStepAuthority? authority = null)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        var leaving = await LeaveCurrentAsync(authority);
        authority?.ThrowIfRevoked();
        var note = CreateNote(false, blocks);
        if (blocks.Count == 0)
        {
            note.Title = emptyTitle;
            note.HasManualTitle = true;
        }

        _updateAutomaticTitle(note);
        EnsureSavedMembership(note);
        _setActive(note);
        IsMenuOpen = false;
        if (leaving is not null) await _resolveCurrentForLeaving(leaving);
        await _saveSnapshot();
        return note;
    }
}

/// <summary>A note taken out of the saved list, with the position it had there.</summary>
public sealed record RemovedNote(NoteDocument Note, int Index);
