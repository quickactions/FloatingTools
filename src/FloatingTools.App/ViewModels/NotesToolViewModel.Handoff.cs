using FloatingTools.App.Models;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.App.ViewModels;

/// <summary>
/// Text from another tool becoming Notes content: a new note, or added to the end of the note
/// opened last. Plain text (translations, recognized text) is kept literally — a "$" is never
/// read as a formula — while a Quick Chat answer is Markdown, read by the Markdown importer.
/// </summary>
public partial class NotesToolViewModel
{
    private const string UnavailableMessage = "Notes cannot be changed right now.";
    private const string MissingNoteMessage = "That note is no longer available. Choose New note instead.";

    // The saved note opened before the current one, for when the current one is not eligible
    // (a temporary note, or a new one that is still empty).
    private Guid? _previousOpenedNoteId;

    /// <summary>
    /// The note "Add to Notes" offers to extend: the saved note opened last (the open one, or
    /// the one before it when the open note is temporary or still empty). Null when Notes
    /// cannot be changed or there is no saved note.
    /// </summary>
    public NoteHandoffTarget? LastOpenedNoteTarget
    {
        get
        {
            if (IsReadOnly || HasLoadFailure) return null;
            var note = ActiveNote is { IsTemporary: false } active && Notes.Contains(active)
                ? active
                : _previousOpenedNoteId is Guid id ? Notes.FirstOrDefault(candidate => candidate.Id == id) : null;
            return note is null ? null : new NoteHandoffTarget(note.Id, note.Title);
        }
    }

    private void RememberOpened(NoteDocument? previous, NoteDocument next)
    {
        if (previous is { IsTemporary: false } && !ReferenceEquals(previous, next) && Notes.Contains(previous))
            _previousOpenedNoteId = previous.Id;
    }

    /// <summary>
    /// A new note holding <paramref name="text"/> as plain paragraphs (no formatting, "$" kept
    /// as text, never read as a formula), titled from its first line and opened. The note the
    /// user was in is saved and left as it was: nothing existing is overwritten.
    /// </summary>
    public Task<OperationResult<Guid>> AddTextNoteAsync(string text, CancellationToken cancellationToken = default) =>
        AddToNotesAsync(text, NotesContentKind.PlainText, appendTo: null, cancellationToken);

    /// <summary>
    /// A new note from Markdown (a Quick Chat answer), read by the same importer as Import
    /// Markdown…: headings, lists, emphasis, code and $formulas$ (validated like any imported
    /// formula) become Notes content. The note is added and opened; nothing existing changes.
    /// </summary>
    public Task<OperationResult<Guid>> AddMarkdownNoteAsync(string markdown, CancellationToken cancellationToken = default) =>
        AddToNotesAsync(markdown, NotesContentKind.Markdown, appendTo: null, cancellationToken);

    /// <summary>
    /// <paramref name="content"/> as a new note (<paramref name="appendTo"/> null) or at the end
    /// of that saved note — never replacing anything in it, as one step Undo takes back — then
    /// saved and opened. Nothing is created or changed when the content cannot be read or the
    /// note is gone. <paramref name="authority"/> is a Controller step's (null: the owner's own
    /// action): asked again after every wait, right before the note is created, selected or changed.
    /// </summary>
    public async Task<OperationResult<Guid>> AddToNotesAsync(
        string content,
        NotesContentKind kind,
        Guid? appendTo,
        CancellationToken cancellationToken = default,
        ControllerStepAuthority? authority = null)
    {
        if (string.IsNullOrWhiteSpace(content))
            return OperationResult<Guid>.Failure(OperationStatus.InvalidInput, "There is no text to add.");
        if (IsReadOnly || HasLoadFailure)
            return OperationResult<Guid>.Failure(OperationStatus.Unavailable, UnavailableMessage);
        cancellationToken.ThrowIfCancellationRequested();
        authority?.ThrowIfRevoked();

        IReadOnlyList<NoteBlock> blocks;
        try
        {
            blocks = kind == NotesContentKind.Markdown
                ? await MarkdownBlocksAsync(content, cancellationToken)
                : PlainTextBlocks(content);
        }
        catch (NoteImportException exception)
        {
            return OperationResult<Guid>.Failure(OperationStatus.Failed, exception.Message);
        }

        if (blocks.Count == 0)
            return OperationResult<Guid>.Failure(OperationStatus.InvalidInput, "There is no text to add.");
        // The note is looked up after the (background) conversion: it may have gone meanwhile, and
        // a caller that stopped meanwhile changes nothing.
        if (IsReadOnly || HasLoadFailure)
            return OperationResult<Guid>.Failure(OperationStatus.Unavailable, UnavailableMessage);
        cancellationToken.ThrowIfCancellationRequested();
        authority?.ThrowIfRevoked();

        try
        {
            if (appendTo is not Guid id)
            {
                ShowNotePage();
                var added = await _collection.AddImportedNoteAsync(blocks, kind == NotesContentKind.Markdown ? "Quick Chat answer" : "Captured text", authority);
                return OperationResult<Guid>.Success(added.Id);
            }

            if (Notes.FirstOrDefault(note => note.Id == id) is not { IsTemporary: false } target)
                return OperationResult<Guid>.Failure(OperationStatus.Unavailable, MissingNoteMessage);

            ShowNotePage();
            if (!ReferenceEquals(target, ActiveNote)) await _collection.SelectNoteAsync(target, authority);
            // Opening the note waited for a save: its content changes only if the caller may still act.
            cancellationToken.ThrowIfCancellationRequested();
            authority?.ThrowIfRevoked();
            if (authority is not null && !Notes.Contains(target))
                return OperationResult<Guid>.Failure(OperationStatus.Unavailable, MissingNoteMessage);
            var evicted = _activeNoteEditor.AppendBlocks(target, blocks, MaximumUndoOperationsPerNote) ?? [];
            MarkNoteChanged(target, scheduleSave: false);
            // A Controller step's text is in the note now: it is saved and reported as added, even when the step is stopped meanwhile.
            var saving = authority is null ? cancellationToken : CancellationToken.None;
            await SaveSnapshotAsync(saving);
            await DeleteUnreferencedAssetsAsync(evicted, saving);
            return OperationResult<Guid>.Success(target.Id);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return OperationResult<Guid>.Failure(OperationStatus.Failed, appendTo is null ? "Could not add the note." : "Could not add to the note.");
        }
    }

    /// <summary>Plain text as one text block: its lines are paragraphs, "$" stays text.</summary>
    internal static IReadOnlyList<NoteBlock> PlainTextBlocks(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
        if (normalized.Length == 0) return [];
        var content = InlineMathText.Serialize([new InlineTextSpan(normalized)]);
        return [new TextNoteBlock { MathEscapes = content.Escapes, Text = content.Text }];
    }

    /// <summary>
    /// A Quick Chat answer's Markdown as Notes blocks. Compact: a note's paragraphs already have
    /// their own spacing, so the importer's blank line between Markdown blocks is left out.
    /// </summary>
    /// <summary>
    /// Markdown copied in Quick Chat that holds a table, pasted at a text caret or selection:
    /// read as "Add to Notes" reads it, inserted as one undoable step. Null when nothing was
    /// inserted (the note or the text changed while it was being read).
    /// </summary>
    public async Task<TextNoteBlock?> PasteMarkdownAsync(
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        string markdown,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly || ActiveNote is not { } note) return null;
        var text = target.Text;
        IReadOnlyList<NoteBlock> blocks;
        try
        {
            blocks = await MarkdownBlocksAsync(markdown, cancellationToken);
        }
        catch (NoteImportException)
        {
            return null;
        }

        if (IsReadOnly || !ReferenceEquals(ActiveNote, note) || !note.Blocks.Contains(target) || target.Text != text)
            return null;
        if (_activeNoteEditor.InsertBlocksIntoText(
                note, target, selectionStart, selectionLength, blocks, MaximumUndoOperationsPerNote) is not { } inserted)
            return null;
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(inserted.EvictedAssets, cancellationToken);
        return inserted.FocusTarget;
    }

    private async Task<IReadOnlyList<NoteBlock>> MarkdownBlocksAsync(string markdown, CancellationToken cancellationToken)
    {
        var result = await MarkdownImport.ConvertAsync(
            System.Text.Encoding.UTF8.GetBytes(markdown.Trim()),
            new MarkdownImportOptions(FloatingTools.App.Notes.Formatting.NotesTextDefaults.Shared.Value.Points, FormulaValidator()) { Compact = true },
            cancellationToken);
        return result.Blocks;
    }
}
