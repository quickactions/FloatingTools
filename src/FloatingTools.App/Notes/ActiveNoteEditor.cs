using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Notes.Tables;
using FloatingTools.App.Services;

namespace FloatingTools.App.Notes;

/// <summary>
/// Coordinates active-note editing mechanics: subscriptions, undo snapshots,
/// debounce scheduling, and document-block mutations. Persistence policy remains
/// with the NotesToolViewModel facade.
/// </summary>
public sealed class ActiveNoteEditor
{
    // Runtime identity only: persisted empty blocks must never be guessed to be placeholders.
    // Weak keys also allow discarded undo snapshots to release their placeholder state.
    private static readonly ConditionalWeakTable<TextNoteBlock, object> AutomaticPlaceholders = new();

    internal static TextNoteBlock CreateAutomaticTextBlock()
    {
        var block = new TextNoteBlock();
        AutomaticPlaceholders.Add(block, new object());
        return block;
    }

    private const double MinimumImageWidth = 60;
    private readonly TimeSpan _debounceDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly HashSet<NoteDocument> _subscribedNotes = [];
    private readonly Dictionary<NoteBlock, NoteDocument> _blockOwners = [];
    // Table cells: tracked for their edits, but never a note's own block (structural edits that
    // split or remove a text block must not take a cell for one).
    private readonly Dictionary<TextNoteBlock, NoteDocument> _cellOwners = [];
    private readonly Dictionary<Guid, List<NoteUndoRecord>> _undoHistories = [];
    private readonly Dictionary<Guid, List<NoteUndoRecord>> _redoHistories = [];
    private readonly Dictionary<Guid, long> _textRevisions = [];
    private long _nextTextRevision;
    private int _changeTrackingSuppressionDepth;
    private CancellationTokenSource? _saveDebounce;
    private ImageNoteBlock? _selectedImageBlock;

    public ActiveNoteEditor(
        TimeSpan? debounceDelay = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(850);
        _delayAsync = delayAsync ?? Task.Delay;
    }

    public event Action<NoteDocument>? NoteMutated;
    public event EventHandler<NotePropertyChangedEventArgs>? NotePropertyChanged;
    public event EventHandler? UndoHistoryChanged;
    public event EventHandler? SelectedImageChanged;

    public ImageNoteBlock? SelectedImageBlock => _selectedImageBlock;

    public Task ScheduleDebouncedSave(Func<CancellationToken, Task> saveAction)
    {
        CancelPendingSave();
        var cancellation = _saveDebounce = new CancellationTokenSource();
        return SaveAfterDelayAsync(cancellation, saveAction);
    }

    public void CancelPendingSave()
    {
        var cancellation = Interlocked.Exchange(ref _saveDebounce, null);
        cancellation?.Cancel();
    }

    private async Task SaveAfterDelayAsync(
        CancellationTokenSource cancellation,
        Func<CancellationToken, Task> saveAction)
    {
        try
        {
            await _delayAsync(_debounceDelay, cancellation.Token);
            if (!cancellation.IsCancellationRequested)
            {
                await saveAction(cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_saveDebounce, cancellation)) _saveDebounce = null;
            cancellation.Dispose();
        }
    }

    public bool NormalizeTextBlocks(NoteDocument note) => NormalizeTextBlocksCore(note);

    public bool NormalizeTextBlocksCore(NoteDocument note)
    {
        var changed = false;
        for (var index = 1; index < note.Blocks.Count;)
        {
            if (note.Blocks[index - 1] is TextNoteBlock previous
                && note.Blocks[index] is TextNoteBlock current
                && NotesCompatibility.CanJoin(previous, current))
            {
                TextBlockFormatting.Join(previous, current);
                note.Blocks.RemoveAt(index);
                changed = true;
                continue;
            }

            index++;
        }

        return EnsureTextBlock(note) || changed;
    }

    private static bool EnsureTextBlock(NoteDocument note)
    {
        if (note.Blocks.OfType<TextNoteBlock>().Any()) return false;

        // Keep every editable note usable, including image/link-only documents.
        // Mutation callers normalize inside their existing undo/change-tracking boundary.
        note.Blocks.Add(CreateAutomaticTextBlock());
        return true;
    }

    public List<NoteBlock> CloneBlocks(IEnumerable<NoteBlock> blocks) =>
        blocks.Select(CloneBlock).ToList();

    public NoteBlock CloneBlock(NoteBlock block)
    {
        var clone = CloneBlockCore(block);
        if (block is TextNoteBlock text && AutomaticPlaceholders.TryGetValue(text, out _))
            AutomaticPlaceholders.Add((TextNoteBlock)clone, new object());
        return clone;
    }

    // Every copy carries what a newer build wrote (preserved properties, unknown blocks):
    // undo snapshots and restores must never drop it.
    private static NoteBlock CloneBlockCore(NoteBlock block) => block switch
    {
        TextNoteBlock text => CopyText(text),
        TableNoteBlock table => NoteTables.Copy(table),
        ImageNoteBlock image => new ImageNoteBlock
        {
            Id = image.Id,
            AssetFileName = image.AssetFileName,
            NaturalWidth = image.NaturalWidth,
            NaturalHeight = image.NaturalHeight,
            DisplayWidth = image.DisplayWidth,
            WidthFraction = image.WidthFraction,
            WidthFractionOf = image.WidthFractionOf,
            Title = image.Title,
            IsCollapsed = image.IsCollapsed,
            AssetPath = image.AssetPath,
            ExtensionData = NotesCompatibility.Copy(image.ExtensionData)
        },
        LinkListNoteBlock links => new LinkListNoteBlock
        {
            Id = links.Id,
            Items = new ObservableCollection<NoteLinkItem>(links.Items.Select(item => new NoteLinkItem
            {
                Id = item.Id,
                Url = item.Url,
                DisplayName = item.DisplayName,
                ExtensionData = NotesCompatibility.Copy(item.ExtensionData)
            })),
            ExtensionData = NotesCompatibility.Copy(links.ExtensionData)
        },
        FormulaNoteBlock formula => new FormulaNoteBlock
        {
            Id = formula.Id,
            Source = formula.Source,
            Syntax = formula.Syntax,
            ExtensionData = NotesCompatibility.Copy(formula.ExtensionData)
        },
        DocumentNoteBlock document => new DocumentNoteBlock
        {
            Id = document.Id,
            AssetFileName = document.AssetFileName,
            FileName = document.FileName,
            Kind = document.Kind,
            Size = document.Size,
            AssetPath = document.AssetPath,
            IsAvailable = document.IsAvailable,
            ExtensionData = NotesCompatibility.Copy(document.ExtensionData)
        },
        UnknownNoteBlock unknown => new UnknownNoteBlock(unknown),
        _ => throw new NotSupportedException(
            $"Unsupported note block type: {block.GetType().Name}")
    };

    public sealed record NoteUndoRecord(List<NoteBlock> Blocks, long TextRevision)
    {
        public long ExpectedTextRevision { get; set; } = TextRevision;
    }

    public bool HasUndoHistory(NoteDocument note) =>
        _undoHistories.TryGetValue(note.Id, out var history) && history.Count > 0;

    public bool CanUndoDocumentOperation(NoteDocument note) =>
        TryPeekValidHistory(_undoHistories, note, out _);

    public bool CanRedoDocumentOperation(NoteDocument note) =>
        TryPeekValidHistory(_redoHistories, note, out _);

    public TextBlockInsertionResult? InsertTextBlock(
        NoteDocument note,
        NoteBlock? anchor,
        int maximumUndoOperations)
    {
        var index = ResolveInsertionIndex(note, anchor);
        if (index < 0) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        var block = new TextNoteBlock();

        using (SuppressChangeTracking())
        {
            var texts = note.Blocks.OfType<TextNoteBlock>().ToArray();
            if (texts.Length == 1 && texts[0].Text.Length == 0
                && AutomaticPlaceholders.TryGetValue(texts[0], out _))
            {
                var placeholderIndex = note.Blocks.IndexOf(texts[0]);
                note.Blocks.RemoveAt(placeholderIndex);
                if (placeholderIndex < index) index--;
            }

            // Keep the explicit boundary even if intervening images/links are later deleted:
            // the next text never joins this one, however many blocks stand between them.
            block.PreserveBoundaryBefore = index > 0;
            if (note.Blocks.Skip(index).OfType<TextNoteBlock>().FirstOrDefault() is { } next)
            {
                next.PreserveBoundaryBefore = true;
            }

            note.Blocks.Insert(index, block);
        }

        return new TextBlockInsertionResult(block, evictedAssets);
    }

    public TextBlockMutationResult? DeleteTextBlock(
        NoteDocument note,
        TextNoteBlock block,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(block, out var owner) || !ReferenceEquals(owner, note)) return null;

        var index = note.Blocks.IndexOf(block);
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking())
        {
            note.Blocks.RemoveAt(index);
            NormalizeTextBlocksCore(note);
        }
        SealStructuralSnapshot(note);

        var focusTarget = note.Blocks
            .Take(Math.Min(index + 1, note.Blocks.Count))
            .OfType<TextNoteBlock>()
            .LastOrDefault()
            ?? note.Blocks.OfType<TextNoteBlock>().FirstOrDefault();
        return new TextBlockMutationResult(focusTarget, evictedAssets);
    }

    public TextBlockMutationResult? MergeEmptyTextBlockBackward(
        NoteDocument note,
        TextNoteBlock emptyBlock,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(emptyBlock, out var owner)
            || !ReferenceEquals(owner, note)
            || !string.IsNullOrEmpty(emptyBlock.Text)) return null;

        var index = note.Blocks.IndexOf(emptyBlock);
        if (index < 0) return null;

        var previous = note.Blocks.Take(index).OfType<TextNoteBlock>().LastOrDefault();
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking())
        {
            note.Blocks.RemoveAt(index);
            NormalizeTextBlocksCore(note);
        }
        SealStructuralSnapshot(note);

        return new TextBlockMutationResult(
            previous ?? note.Blocks.OfType<TextNoteBlock>().FirstOrDefault(),
            evictedAssets);
    }

    public ImageInsertionResult? InsertImageIntoText(
        NoteDocument note,
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        ImageBlockData image,
        double availableWidth,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;

        var imageBlock = CreateImageBlock(image);
        var (focusTarget, evictedAssets) = InsertBlockIntoText(
            note, target, selectionStart, selectionLength, [imageBlock], maximumUndoOperations);
        return new ImageInsertionResult(note, imageBlock, focusTarget, evictedAssets);
    }

    /// <summary>
    /// Inserts a structural block at a text caret or selection as one undoable step:
    /// the selection is replaced, the text splits around the block, and a line break
    /// at the split point is consumed so no blank line remains.
    /// </summary>
    private (TextNoteBlock FocusTarget, string[] EvictedAssets) InsertBlockIntoText(
        NoteDocument note,
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        IReadOnlyList<NoteBlock> blocks,
        int maximumUndoOperations)
    {
        var start = Math.Clamp(selectionStart, 0, target.Text.Length);
        var length = Math.Clamp(selectionLength, 0, target.Text.Length - start);
        var before = target.Text[..start];
        var after = target.Text[(start + length)..];
        var consumedSplitBoundary = false;
        if (before.Length > 0 && after.Length > 0)
        {
            if (after.StartsWith("\r\n", StringComparison.Ordinal))
            {
                after = after[2..];
                consumedSplitBoundary = true;
            }
            else if (after.StartsWith('\n'))
            {
                after = after[1..];
                consumedSplitBoundary = true;
            }
            else if (before.EndsWith("\r\n", StringComparison.Ordinal))
            {
                before = before[..^2];
                consumedSplitBoundary = true;
            }
            else if (before.EndsWith('\n'))
            {
                before = before[..^1];
                consumedSplitBoundary = true;
            }
        }
        var focusTarget = target;
        var index = note.Blocks.IndexOf(target);
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);

        // Each part keeps its meaning, and original inputs and formatting follow their text.
        var (beforePart, afterPart) = InlineMathText.Split(
            target.Text, target.MathInputs, target.MathEscapes, before.Length, target.Text.Length - after.Length);
        var (beforeFormatting, afterFormatting) = TextBlockFormatting.Split(
            target, before.Length, target.Text.Length - after.Length, beforePart, afterPart);
        // A newer build's formatting stays where it was (the block it describes); it is never split.
        var keepsOpaque = TextBlockFormatting.HasOpaqueFormatting(target);
        using (SuppressChangeTracking())
        {
            if (before.Length == 0 && after.Length > 0)
            {
                // Math metadata first: a rich text editor reloads when Text changes.
                SetContent(target, afterPart, keepsOpaque ? target.Formatting : afterFormatting);
                InsertAll(index);
                // The line that was there does not join inserted text.
                if (blocks[^1] is TextNoteBlock) target.PreserveBoundaryBefore = true;
            }
            else
            {
                SetContent(target, beforePart, keepsOpaque ? target.Formatting : beforeFormatting);
                InsertAll(index + 1);
                // A nonempty suffix is document content, not an automatic editor.
                if (after.Length > 0)
                {
                    focusTarget = new TextNoteBlock
                    {
                        Text = afterPart.Text,
                        // After inserted text, the rest of the line stays its own paragraph.
                        PreserveBoundaryBefore = consumedSplitBoundary || blocks[^1] is TextNoteBlock,
                        MathInputs = afterPart.Inputs.Count > 0 ? afterPart.Inputs.ToList() : null,
                        MathEscapes = afterPart.Escapes,
                        Formatting = keepsOpaque ? null : afterFormatting
                    };
                    note.Blocks.Insert(index + 1 + blocks.Count, focusTarget);
                }
                // An empty paragraph that only gave the place is not left above inserted text.
                else if (target.Text.Length == 0 && blocks[0] is TextNoteBlock)
                {
                    note.Blocks.Remove(target);
                    if (ReferenceEquals(focusTarget, target))
                        focusTarget = blocks.OfType<TextNoteBlock>().Last();
                }
            }
            EnsureTextBlock(note);
        }
        SealStructuralSnapshot(note);

        return (focusTarget, evictedAssets);

        void InsertAll(int at)
        {
            foreach (var block in blocks)
            {
                if (block is TextNoteBlock text) text.PreserveBoundaryBefore = at > 0;
                note.Blocks.Insert(at++, block);
            }
        }

        static void SetContent(TextNoteBlock text, InlineMathContent content, NoteTextFormatting? formatting)
        {
            text.MathInputs = content.Inputs.Count > 0 ? content.Inputs.ToList() : null;
            text.MathEscapes = content.Escapes;
            text.Formatting = formatting;
            text.Text = content.Text;
        }
    }

    public ImageInsertionResult? InsertImageAfterBlock(
        NoteDocument note,
        NoteBlock target,
        ImageBlockData image,
        double availableWidth,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;

        return InsertImageAt(note, note.Blocks.IndexOf(target) + 1, image, maximumUndoOperations);
    }

    /// <summary>Inserts at an insertion-zone boundary: before <paramref name="anchor"/>, or at the end when null.</summary>
    public ImageInsertionResult? InsertImageBeforeBlock(
        NoteDocument note,
        NoteBlock? anchor,
        ImageBlockData image,
        double availableWidth,
        int maximumUndoOperations)
    {
        var index = ResolveInsertionIndex(note, anchor);
        return index < 0 ? null : InsertImageAt(note, index, image, maximumUndoOperations);
    }

    // ------------------------------------------------------------------ documents (N9)

    /// <summary>A document block at a text caret or selection, splitting the text like an image.</summary>
    public DocumentInsertionResult? InsertDocumentIntoText(
        NoteDocument note,
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        DocumentNoteBlock document,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;
        var (focusTarget, evictedAssets) = InsertBlockIntoText(
            note, target, selectionStart, selectionLength, [document], maximumUndoOperations);
        return new DocumentInsertionResult(note, document, focusTarget, evictedAssets);
    }

    public DocumentInsertionResult? InsertDocumentAfterBlock(
        NoteDocument note,
        NoteBlock target,
        DocumentNoteBlock document,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;
        var (focusTarget, evictedAssets) = InsertBlockAt(note, note.Blocks.IndexOf(target) + 1, document, maximumUndoOperations);
        return new DocumentInsertionResult(note, document, focusTarget, evictedAssets);
    }

    /// <summary>At an insertion-zone boundary: before <paramref name="anchor"/>, or at the end when null.</summary>
    public DocumentInsertionResult? InsertDocumentBeforeBlock(
        NoteDocument note,
        NoteBlock? anchor,
        DocumentNoteBlock document,
        int maximumUndoOperations)
    {
        var index = ResolveInsertionIndex(note, anchor);
        if (index < 0) return null;
        var (focusTarget, evictedAssets) = InsertBlockAt(note, index, document, maximumUndoOperations);
        return new DocumentInsertionResult(note, document, focusTarget, evictedAssets);
    }

    /// <summary>
    /// Removes a document block as one undoable step. Its file stays: undo history still holds
    /// the block, and the caller passes the asset to the conservative cleanup, which keeps it
    /// while anything (a note, undo, data of a newer build) refers to it.
    /// </summary>
    public DocumentDeletionResult? DeleteDocument(
        NoteDocument note,
        DocumentNoteBlock document,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(document, out var owner) || !ReferenceEquals(owner, note)) return null;
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking()) note.Blocks.Remove(document);
        NormalizeActiveTextBlocks(note);
        SealStructuralSnapshot(note);
        return new DocumentDeletionResult(document.AssetFileName, evictedAssets);
    }

    /// <summary>
    /// Pasted content with its own structure (text and tables) at a text caret or selection,
    /// splitting the text like an image, as one undoable step.
    /// </summary>
    public (TextNoteBlock FocusTarget, string[] EvictedAssets)? InsertBlocksIntoText(
        NoteDocument note,
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        IReadOnlyList<NoteBlock> blocks,
        int maximumUndoOperations)
    {
        if (blocks.Count == 0 || !TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;
        return InsertBlockIntoText(note, target, selectionStart, selectionLength, blocks, maximumUndoOperations);
    }

    // ------------------------------------------------------------------ tables

    /// <summary>A table at a text caret or selection, splitting the text like an image.</summary>
    public TableInsertionResult? InsertTableIntoText(
        NoteDocument note,
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        TableNoteBlock table,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;
        var (_, evictedAssets) = InsertBlockIntoText(note, target, selectionStart, selectionLength, [table], maximumUndoOperations);
        return new TableInsertionResult(table, evictedAssets);
    }

    /// <summary>A table at an insertion-zone boundary: before <paramref name="anchor"/>, or at the end when null.</summary>
    public TableInsertionResult? InsertTableBeforeBlock(
        NoteDocument note,
        NoteBlock? anchor,
        TableNoteBlock table,
        int maximumUndoOperations)
    {
        var index = ResolveInsertionIndex(note, anchor);
        if (index < 0) return null;
        var (_, evictedAssets) = InsertBlockAt(note, index, table, maximumUndoOperations);
        SealStructuralSnapshot(note);
        return new TableInsertionResult(table, evictedAssets);
    }

    /// <summary>
    /// A structural table edit (a row or column added or removed, the header changed) as one
    /// undoable step: <paramref name="replacement"/> (from <see cref="NoteTables"/>) takes the
    /// table's place. Null when nothing changed or the table is not in the note.
    /// </summary>
    public string[]? ReplaceTable(
        NoteDocument note,
        TableNoteBlock current,
        TableNoteBlock replacement,
        int maximumUndoOperations)
    {
        if (ReferenceEquals(current, replacement)) return null;
        if (!TryGetOwner(current, out var owner) || !ReferenceEquals(owner, note)) return null;
        var index = note.Blocks.IndexOf(current);
        if (index < 0) return null;
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking()) note.Blocks[index] = replacement;
        SealStructuralSnapshot(note);
        return evictedAssets;
    }

    /// <summary>Removes a whole table as one undoable step (undo brings it back with its cells).</summary>
    public string[]? DeleteTable(NoteDocument note, TableNoteBlock table, int maximumUndoOperations)
    {
        if (!TryGetOwner(table, out var owner) || !ReferenceEquals(owner, note)) return null;
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking())
        {
            var index = note.Blocks.IndexOf(table);
            note.Blocks.RemoveAt(index);
            // The table stood between two paragraphs (inserting it took their line break):
            // they join as two lines again, not as one run of text.
            if (index > 0 && index < note.Blocks.Count
                && note.Blocks[index - 1] is TextNoteBlock { Text.Length: > 0 } previous
                && note.Blocks[index] is TextNoteBlock { Text.Length: > 0 } next
                && NotesCompatibility.CanJoin(previous, next))
                note.Blocks.Insert(index, new TextNoteBlock { Text = "\n" });
        }

        NormalizeActiveTextBlocks(note);
        SealStructuralSnapshot(note);
        return evictedAssets;
    }

    private ImageInsertionResult InsertImageAt(
        NoteDocument note,
        int index,
        ImageBlockData image,
        int maximumUndoOperations)
    {
        var imageBlock = CreateImageBlock(image);
        var (focusTarget, evictedAssets) = InsertBlockAt(note, index, imageBlock, maximumUndoOperations);
        return new ImageInsertionResult(note, imageBlock, focusTarget, evictedAssets);
    }

    private (TextNoteBlock FocusTarget, string[] EvictedAssets) InsertBlockAt(
        NoteDocument note,
        int index,
        NoteBlock block,
        int maximumUndoOperations)
    {
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking())
        {
            note.Blocks.Insert(index, block);
            EnsureTextBlock(note);
        }

        var focusTarget = note.Blocks.Skip(index + 1).OfType<TextNoteBlock>().FirstOrDefault()
            ?? note.Blocks.OfType<TextNoteBlock>().Last();
        return (focusTarget, evictedAssets);
    }

    /// <summary>
    /// Content from another tool at the end of <paramref name="note"/>, as one undoable step:
    /// nothing existing changes (an automatic, never-used empty text block is the only thing
    /// replaced), and the first new text block keeps its own boundary, so its direction and
    /// formatting stay its own.
    /// </summary>
    public string[]? AppendBlocks(NoteDocument note, IReadOnlyList<NoteBlock> blocks, int maximumUndoOperations)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        if (blocks.Count == 0) return null;
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking())
        {
            if (note.Blocks.Count == 1 && note.Blocks[0] is TextNoteBlock { Text.Length: 0 } only
                && AutomaticPlaceholders.TryGetValue(only, out _))
            {
                note.Blocks.RemoveAt(0);
            }

            var first = true;
            foreach (var block in blocks)
            {
                if (block is TextNoteBlock text && (first || text.PreserveBoundaryBefore))
                    text.PreserveBoundaryBefore = note.Blocks.Count > 0;
                note.Blocks.Add(block);
                first = false;
            }

            EnsureTextBlock(note);
        }

        SealStructuralSnapshot(note);
        return evictedAssets;
    }

    public FormulaInsertionResult? InsertFormulaIntoText(
        NoteDocument note,
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(target, out var owner) || !ReferenceEquals(owner, note)) return null;

        var formula = new FormulaNoteBlock();
        var (_, evictedAssets) = InsertBlockIntoText(
            note, target, selectionStart, selectionLength, [formula], maximumUndoOperations);
        return new FormulaInsertionResult(note, formula, _undoHistories[note.Id][^1], evictedAssets);
    }

    /// <summary>Inserts at an insertion-zone boundary: before <paramref name="anchor"/>, or at the end when null.</summary>
    public FormulaInsertionResult? InsertFormulaBeforeBlock(
        NoteDocument note,
        NoteBlock? anchor,
        int maximumUndoOperations)
    {
        var index = ResolveInsertionIndex(note, anchor);
        if (index < 0) return null;

        var formula = new FormulaNoteBlock();
        var (_, evictedAssets) = InsertBlockAt(note, index, formula, maximumUndoOperations);
        SealStructuralSnapshot(note);
        return new FormulaInsertionResult(note, formula, _undoHistories[note.Id][^1], evictedAssets);
    }

    /// <summary>Commits an edited source as one undoable step; null when nothing changed.</summary>
    public string[]? SetFormulaSource(
        NoteDocument note,
        FormulaNoteBlock formula,
        string source,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(formula, out var owner) || !ReferenceEquals(owner, note)) return null;
        if (string.Equals(formula.Source, source, StringComparison.Ordinal)) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking()) formula.Source = source;
        SealStructuralSnapshot(note);
        return evictedAssets;
    }

    /// <summary>
    /// Gives a just-inserted formula its first source inside the insertion's undo step,
    /// so one Undo removes the new formula and one Redo restores it with its source.
    /// Null when other history was recorded since; commit it as a normal edit instead.
    /// </summary>
    public string[]? CompleteInsertedFormula(
        NoteDocument note,
        FormulaNoteBlock formula,
        NoteUndoRecord insertion,
        string source)
    {
        if (!TryGetOwner(formula, out var owner) || !ReferenceEquals(owner, note)
            || !_undoHistories.TryGetValue(note.Id, out var history)
            || history.Count == 0
            || !ReferenceEquals(history[^1], insertion)
            || insertion.ExpectedTextRevision != GetTextRevision(note))
        {
            return null;
        }

        using (SuppressChangeTracking()) formula.Source = source;
        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return [];
    }

    public string[]? DeleteFormula(
        NoteDocument note,
        FormulaNoteBlock formula,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(formula, out var owner) || !ReferenceEquals(owner, note)) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking()) note.Blocks.Remove(formula);
        NormalizeActiveTextBlocks(note);
        SealStructuralSnapshot(note);
        return evictedAssets;
    }

    /// <summary>
    /// Takes back a just-inserted block that never received content (a new formula
    /// cancelled or committed empty): the document returns to exactly its state before
    /// the insertion and no undo or redo step remains. False when anything else has
    /// changed since the insertion; the caller then deletes the block normally.
    /// </summary>
    public bool TryDiscardInsertion(
        NoteDocument note,
        NoteUndoRecord insertion,
        Action<ImageNoteBlock> initializeImage)
    {
        if (!_undoHistories.TryGetValue(note.Id, out var history)
            || history.Count == 0
            || !ReferenceEquals(history[^1], insertion)
            || insertion.ExpectedTextRevision != GetTextRevision(note))
        {
            return false;
        }

        history.RemoveAt(history.Count - 1);
        if (history.Count == 0) _undoHistories.Remove(note.Id);
        ReconcileBlocks(note, insertion.Blocks, initializeImage);
        _textRevisions[note.Id] = insertion.TextRevision;
        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // Returns to a snapshot while keeping every surviving block instance, so the view
    // keeps its block containers: a click that discarded an untouched insertion still
    // reaches the block, text or image the user pressed.
    private void ReconcileBlocks(
        NoteDocument note,
        IReadOnlyList<NoteBlock> snapshot,
        Action<ImageNoteBlock> initializeImage)
    {
        var existing = note.Blocks.ToDictionary(block => block.Id);
        using (SuppressChangeTracking())
        {
            var desired = new List<NoteBlock>(snapshot.Count);
            foreach (var saved in snapshot)
            {
                if (existing.TryGetValue(saved.Id, out var current) && TryAdoptSnapshot(current, saved))
                {
                    desired.Add(current);
                    continue;
                }

                var clone = CloneBlock(saved);
                if (clone is ImageNoteBlock image) initializeImage(image);
                desired.Add(clone);
            }

            for (var index = 0; index < desired.Count; index++)
            {
                var at = note.Blocks.IndexOf(desired[index]);
                if (at == index) continue;
                if (at > index) note.Blocks.Move(at, index);
                else note.Blocks.Insert(index, desired[index]);
            }

            while (note.Blocks.Count > desired.Count) note.Blocks.RemoveAt(note.Blocks.Count - 1);
            NormalizeTextBlocksCore(note);
        }
    }

    private static bool TryAdoptSnapshot(NoteBlock current, NoteBlock saved)
    {
        switch (current, saved)
        {
            case (TextNoteBlock text, TextNoteBlock savedText):
                // Math metadata first: a rich text editor reloads when Text changes.
                text.MathInputs = savedText.MathInputs?.ToList();
                text.MathEscapes = savedText.MathEscapes;
                text.Formatting = savedText.Formatting;
                text.Text = savedText.Text;
                text.PreserveBoundaryBefore = savedText.PreserveBoundaryBefore;
                text.ExtensionData = NotesCompatibility.Copy(savedText.ExtensionData);
                AutomaticPlaceholders.Remove(text);
                if (AutomaticPlaceholders.TryGetValue(savedText, out _)) AutomaticPlaceholders.Add(text, new object());
                return true;
            case (FormulaNoteBlock formula, FormulaNoteBlock savedFormula) when !formula.IsEditing:
                formula.Source = savedFormula.Source;
                formula.Syntax = savedFormula.Syntax;
                formula.ExtensionData = NotesCompatibility.Copy(savedFormula.ExtensionData);
                return true;
            case (ImageNoteBlock image, ImageNoteBlock savedImage)
                when string.Equals(image.AssetFileName, savedImage.AssetFileName, StringComparison.Ordinal):
                image.SetSize(savedImage.DisplayWidth, savedImage.WidthFraction, savedImage.WidthFractionOf);
                image.Title = savedImage.Title;
                image.ExtensionData = NotesCompatibility.Copy(savedImage.ExtensionData);
                return true;
            case (LinkListNoteBlock links, LinkListNoteBlock savedLinks):
                return links.Items.Select(item => (item.Id, item.Url, item.DisplayName))
                    .SequenceEqual(savedLinks.Items.Select(item => (item.Id, item.Url, item.DisplayName)));
            case (UnknownNoteBlock, UnknownNoteBlock):
                return true; // never edited: the same block is the saved one

            default:
                return false;
        }
    }

    public ImageDeletionResult? DeleteImage(
        NoteDocument note,
        ImageNoteBlock image,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(image, out var owner) || !ReferenceEquals(owner, note)) return null;

        var assetFileName = image.AssetFileName;
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking())
        {
            note.Blocks.Remove(image);
        }

        NormalizeActiveTextBlocks(note);
        SealStructuralSnapshot(note);
        SelectImage(null);
        return new ImageDeletionResult(assetFileName, evictedAssets);
    }

    public string[]? RenameImage(NoteDocument note, ImageNoteBlock image,
        string? title, int maximumUndoOperations)
    {
        if (!TryGetOwner(image, out var owner) || !ReferenceEquals(owner, note)) return null;
        title = ImageTitlePolicy.Normalize(title);
        if (image.Title == title) return null;
        var assets = PushUndoSnapshot(note, maximumUndoOperations);
        image.Title = title;
        return assets;
    }

    public void ResizeImage(ImageNoteBlock image, double requestedWidth, double availableWidth)
    {
        var width = ClampImageWidth(requestedWidth, availableWidth);
        image.SetChosenWidth(width, NoteImageLayout.FractionFor(width, availableWidth));
    }

    public ImageResizeCommitResult? CommitImageResize(
        NoteDocument note,
        ImageNoteBlock image,
        double requestedWidth,
        double availableWidth,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(image, out _)) return null;

        var finalWidth = ClampImageWidth(requestedWidth, availableWidth);
        var fraction = NoteImageLayout.FractionFor(finalWidth, availableWidth);
        // Nothing to undo when the drag ends where it started (the same width, the same relative size).
        if (Math.Abs(finalWidth - image.DisplayWidth) < 0.01 && image.HasValidWidthFraction
            && Math.Abs(fraction - image.WidthFraction!.Value) < 0.0005) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        image.SetChosenWidth(finalWidth, fraction);
        return new ImageResizeCommitResult(evictedAssets);
    }

    public LinkListBlockInsertionResult? InsertLinkListBlock(
        NoteDocument note,
        NoteBlock? anchor,
        int maximumUndoOperations)
    {
        var index = ResolveInsertionIndex(note, anchor);
        if (index < 0) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        var block = new LinkListNoteBlock();
        using (SuppressChangeTracking()) note.Blocks.Insert(index, block);
        return new LinkListBlockInsertionResult(note, block, evictedAssets);
    }

    public LinkTokenCommitMutationResult CommitLinkTokens(
        LinkListNoteBlock block,
        string input,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(block, out var note)) return new([], input);

        var accepted = new List<NoteLinkItem>();
        var invalid = new List<string>();
        var tokens = LinkTokenParser.Parse(input);
        if (tokens.Any(token => LinkUrlValidator.TryValidate(token, out _)))
        {
            PushUndoSnapshot(note, maximumUndoOperations);
        }

        foreach (var token in tokens)
        {
            if (!LinkUrlValidator.TryValidate(token, out var url))
            {
                invalid.Add(token);
                continue;
            }

            var item = new NoteLinkItem { Url = url, DisplayName = url };
            block.Items.Add(item);
            accepted.Add(item);
        }

        return new(accepted, string.Join(' ', invalid));
    }

    public LinkListMutationResult? DeleteLinkListBlock(
        LinkListNoteBlock block,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(block, out var note)) return null;
        return DeleteLinkListBlockCore(note, block, maximumUndoOperations);
    }

    public LinkListItemMutationResult? EditLinkItem(
        LinkListNoteBlock block,
        NoteLinkItem item,
        string displayName,
        string url,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(block, out var note)
            || !block.Items.Contains(item)
            || !LinkUrlValidator.TryValidate(url, out var safeUrl)) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        item.Url = safeUrl;
        item.DisplayName = string.IsNullOrWhiteSpace(displayName) ? safeUrl : displayName.Trim();
        return new LinkListItemMutationResult(note, evictedAssets);
    }

    public LinkListItemMutationResult? DeleteLinkItem(
        LinkListNoteBlock block,
        NoteLinkItem item,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(block, out var note) || !block.Items.Contains(item)) return null;

        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        block.Items.Remove(item);
        return new LinkListItemMutationResult(note, evictedAssets);
    }

    public LinkListBackspaceMutationResult? DeleteLastLinkItemOrBlock(
        LinkListNoteBlock block,
        int maximumUndoOperations)
    {
        if (!TryGetOwner(block, out var note)) return null;

        if (block.Items.Count > 0)
        {
            var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
            block.Items.RemoveAt(block.Items.Count - 1);
            return new LinkListBackspaceMutationResult(note, false, evictedAssets);
        }

        var deleted = DeleteLinkListBlockCore(note, block, maximumUndoOperations);
        return new LinkListBackspaceMutationResult(deleted.Note, true, deleted.EvictedAssets);
    }

    public bool NormalizeActiveTextBlocks(NoteDocument note)
    {
        using (SuppressChangeTracking()) return NormalizeTextBlocks(note);
    }

    public string[] PushUndoSnapshot(NoteDocument note, int maximumUndoOperations)
    {
        // Return assets from the abandoned branch to the existing cleanup path.
        _redoHistories.Remove(note.Id, out var abandonedRedo);
        if (!_undoHistories.TryGetValue(note.Id, out var history))
        {
            history = [];
            _undoHistories[note.Id] = history;
        }

        history.Add(new NoteUndoRecord(CloneBlocks(note.Blocks), GetTextRevision(note)));
        string[] evictedAssets = abandonedRedo is null
            ? []
            : AssetNames(abandonedRedo.SelectMany(record => record.Blocks));
        if (history.Count > maximumUndoOperations)
        {
            evictedAssets = evictedAssets.Concat(AssetNames(history[0].Blocks)).ToArray();
            history.RemoveAt(0);
        }

        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return evictedAssets;
    }

    private long GetTextRevision(NoteDocument note) =>
        _textRevisions.GetValueOrDefault(note.Id);

    private void SealStructuralSnapshot(NoteDocument note)
    {
        if (_undoHistories.TryGetValue(note.Id, out var history) && history.Count > 0)
        {
            history[^1].ExpectedTextRevision = GetTextRevision(note);
            UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool TryPeekValidHistory(
        Dictionary<Guid, List<NoteUndoRecord>> histories,
        NoteDocument note,
        out NoteUndoRecord record)
    {
        record = null!;
        if (!histories.TryGetValue(note.Id, out var history) || history.Count == 0)
            return false;
        record = history[^1];
        return record.ExpectedTextRevision == GetTextRevision(note);
    }

    public bool TryUndoDocumentOperation(NoteDocument note, Action<ImageNoteBlock> initializeImage) =>
        TryNavigateDocumentHistory(note, _undoHistories, _redoHistories, initializeImage);

    public bool TryRedoDocumentOperation(NoteDocument note, Action<ImageNoteBlock> initializeImage) =>
        TryNavigateDocumentHistory(note, _redoHistories, _undoHistories, initializeImage);

    private bool TryNavigateDocumentHistory(
        NoteDocument note,
        Dictionary<Guid, List<NoteUndoRecord>> source,
        Dictionary<Guid, List<NoteUndoRecord>> destination,
        Action<ImageNoteBlock> initializeImage)
    {
        if (!TryPeekValidHistory(source, note, out var target)) return false;

        var current = new NoteUndoRecord(CloneBlocks(note.Blocks), GetTextRevision(note));
        source[note.Id].RemoveAt(source[note.Id].Count - 1);
        if (source[note.Id].Count == 0) source.Remove(note.Id);
        RestoreBlocks(note, target.Blocks, initializeImage);
        _textRevisions[note.Id] = target.TextRevision;
        current.ExpectedTextRevision = target.TextRevision;
        if (!destination.TryGetValue(note.Id, out var history))
            destination[note.Id] = history = [];
        history.Add(current);
        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool TryPopUndoSnapshot(NoteDocument note, out NoteUndoRecord record)
    {
        record = null!;
        if (!_undoHistories.TryGetValue(note.Id, out var history) || history.Count == 0)
        {
            return false;
        }

        record = history[^1];
        history.RemoveAt(history.Count - 1);
        if (history.Count == 0) _undoHistories.Remove(note.Id);
        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public string[] DiscardUndoHistory(Guid noteId)
    {
        _undoHistories.Remove(noteId, out var history);
        _redoHistories.Remove(noteId, out var redo);
        _textRevisions.Remove(noteId);
        if (history is null && redo is null) return [];

        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return AssetNames((history ?? []).Concat(redo ?? []).SelectMany(record => record.Blocks));
    }

    public string[] DiscardAllUndoHistory()
    {
        var assets = AssetNames(_undoHistories.Values
            .SelectMany(history => history)
            .Concat(_redoHistories.Values.SelectMany(history => history))
            .SelectMany(record => record.Blocks));
        _undoHistories.Clear();
        _redoHistories.Clear();
        _textRevisions.Clear();
        UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        return assets;
    }

    public IEnumerable<string> GetReferencedUndoAssetNames() =>
        AssetNames(_undoHistories.Values.Concat(_redoHistories.Values)
            .SelectMany(history => history)
            .SelectMany(record => record.Blocks));

    /// <summary>Every asset the note's blocks own (images and documents).</summary>
    public IEnumerable<string> GetAssetNames(NoteDocument note) =>
        AssetNames(note.Blocks);

    /// <summary>Every block held by undo and redo history.</summary>
    public IEnumerable<NoteBlock> GetUndoSnapshotBlocks() =>
        _undoHistories.Values.Concat(_redoHistories.Values)
            .SelectMany(history => history)
            .SelectMany(record => record.Blocks);

    public void SelectImage(ImageNoteBlock? image)
    {
        var previous = _selectedImageBlock;
        if (previous is not null)
        {
            previous.IsSelected = false;
        }

        _selectedImageBlock = image;
        if (image is not null)
        {
            image.IsSelected = true;
        }

        if (!ReferenceEquals(previous, image))
        {
            SelectedImageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RestoreBlocks(
        NoteDocument note,
        IReadOnlyList<NoteBlock> snapshot,
        Action<ImageNoteBlock> initializeImage)
    {
        var collapseStates = note.Blocks.OfType<ImageNoteBlock>()
            .ToDictionary(image => image.Id, image => image.IsCollapsed);
        using (SuppressChangeTracking())
        {
            // Clear() reports no removed items: release the replaced blocks (and their cells) here,
            // or every undo would keep the previous blocks alive in the owner map.
            foreach (var block in note.Blocks) UnsubscribeBlock(block);
            note.Blocks.Clear();
            foreach (var block in CloneBlocks(snapshot))
            {
                if (block is ImageNoteBlock image)
                {
                    if (collapseStates.TryGetValue(image.Id, out var collapsed)) image.IsCollapsed = collapsed;
                    initializeImage(image);
                }
                note.Blocks.Add(block);
            }

            NormalizeTextBlocksCore(note);
        }
    }

    /// <summary>
    /// The asset files blocks own — one rule for images, captures and documents, so references,
    /// undo history and cleanup treat every Notes-owned file the same way.
    /// </summary>
    internal static string[] AssetNames(IEnumerable<NoteBlock> blocks) =>
        blocks.Select(block => block switch
            {
                ImageNoteBlock image => image.AssetFileName,
                DocumentNoteBlock document => document.AssetFileName,
                _ => null
            })
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static double ClampImageWidth(double requestedWidth, double availableWidth)
    {
        var maximum = Math.Max(MinimumImageWidth, availableWidth);
        return Math.Clamp(requestedWidth, MinimumImageWidth, maximum);
    }

    private static ImageNoteBlock CreateImageBlock(ImageBlockData image)
    {
        return new ImageNoteBlock
        {
            AssetFileName = image.AssetFileName,
            AssetPath = image.AssetPath,
            NaturalWidth = image.NaturalWidth,
            NaturalHeight = image.NaturalHeight,
            DisplayWidth = image.NaturalWidth,
            Title = ImageTitlePolicy.Normalize(image.Title)
        };
    }

    private LinkListMutationResult DeleteLinkListBlockCore(
        NoteDocument note,
        LinkListNoteBlock block,
        int maximumUndoOperations)
    {
        var evictedAssets = PushUndoSnapshot(note, maximumUndoOperations);
        using (SuppressChangeTracking()) note.Blocks.Remove(block);
        NormalizeActiveTextBlocks(note);
        SealStructuralSnapshot(note);
        return new LinkListMutationResult(note, evictedAssets);
    }

    /// <summary>A text block (a paragraph block or a table cell) with everything it carries.</summary>
    internal static TextNoteBlock CopyText(TextNoteBlock text) => new()
    {
        Id = text.Id,
        Text = text.Text,
        PreserveBoundaryBefore = text.PreserveBoundaryBefore,
        MathInputs = text.MathInputs?.ToList(),
        MathEscapes = text.MathEscapes,
        Formatting = text.Formatting, // immutable: shared
        ExtensionData = NotesCompatibility.Copy(text.ExtensionData)
    };

    private int ResolveInsertionIndex(NoteDocument note, NoteBlock? anchor)
    {
        if (anchor is null) return note.Blocks.Count;
        if (!TryGetOwner(anchor, out var owner) || !ReferenceEquals(owner, note)) return -1;
        return note.Blocks.IndexOf(anchor);
    }

    public void Subscribe(NoteDocument note)
    {
        if (!_subscribedNotes.Add(note)) return;

        // Repair loaded notes before subscribing, without retitling or creating undo history.
        EnsureTextBlock(note);
        note.PropertyChanged += OnNoteChanged;
        note.Blocks.CollectionChanged += OnBlocksCollectionChanged;
        foreach (var block in note.Blocks) SubscribeBlock(note, block);
        ImageTitlePolicy.RefreshDisplayTitles(note);
    }

    public void Unsubscribe(NoteDocument note)
    {
        if (!_subscribedNotes.Remove(note)) return;

        note.PropertyChanged -= OnNoteChanged;
        note.Blocks.CollectionChanged -= OnBlocksCollectionChanged;
        foreach (var block in note.Blocks) UnsubscribeBlock(block);
    }

    public bool TryGetOwner(NoteBlock block, out NoteDocument owner) =>
        _blockOwners.TryGetValue(block, out owner!);

    public IDisposable SuppressChangeTracking()
    {
        _changeTrackingSuppressionDepth++;
        return new ChangeTrackingSuppression(this);
    }

    private bool IsChangeTrackingSuppressed => _changeTrackingSuppressionDepth > 0;

    private void ReleaseChangeTrackingSuppression() => _changeTrackingSuppressionDepth--;

    private void SubscribeBlock(NoteDocument note, NoteBlock block)
    {
        _blockOwners[block] = note;
        block.PropertyChanged += OnBlockChanged;
        // A table's cells are text blocks of the note: their edits are the note's edits.
        if (block is TableNoteBlock table)
        {
            foreach (var cell in table.Cells)
            {
                _cellOwners[cell] = note;
                cell.PropertyChanged += OnBlockChanged;
            }
        }
    }

    private void UnsubscribeBlock(NoteBlock block)
    {
        block.PropertyChanged -= OnBlockChanged;
        _blockOwners.Remove(block);
        if (block is TableNoteBlock table)
        {
            foreach (var cell in table.Cells)
            {
                cell.PropertyChanged -= OnBlockChanged;
                _cellOwners.Remove(cell);
            }
        }
    }

    private void OnBlocksCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var note = _subscribedNotes.FirstOrDefault(candidate => ReferenceEquals(candidate.Blocks, sender));
        if (note is null) return;

        if (e.OldItems is not null)
        {
            foreach (NoteBlock block in e.OldItems) UnsubscribeBlock(block);
        }

        if (e.NewItems is not null)
        {
            foreach (NoteBlock block in e.NewItems) SubscribeBlock(note, block);
        }

        ImageTitlePolicy.RefreshDisplayTitles(note);
        if (!IsChangeTrackingSuppressed) NoteMutated?.Invoke(note);
    }

    private void OnBlockChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Once used for text, a placeholder becomes an ordinary user block even if later cleared.
        if (sender is TextNoteBlock { Text.Length: > 0 } text
            && e.PropertyName == nameof(TextNoteBlock.Text))
            AutomaticPlaceholders.Remove(text);

        if (sender is not NoteBlock block) return;
        if (!TryGetOwner(block, out var note)
            && !(block is TextNoteBlock cell && _cellOwners.TryGetValue(cell, out note!))) return;

        // Formatting is content too: a structural undo snapshot taken before it changed is stale.
        if (block is TextNoteBlock && e.PropertyName is nameof(TextNoteBlock.Text) or nameof(TextNoteBlock.Formatting))
        {
            _textRevisions[note.Id] = ++_nextTextRevision;
            UndoHistoryChanged?.Invoke(this, EventArgs.Empty);
        }

        if (IsChangeTrackingSuppressed) return;
        if (block is ImageNoteBlock && e.PropertyName == nameof(ImageNoteBlock.Title))
            ImageTitlePolicy.RefreshDisplayTitles(note);

        if (block is ImageNoteBlock
            && e.PropertyName is nameof(ImageNoteBlock.IsSelected)
                or nameof(ImageNoteBlock.AssetPath)
                or nameof(ImageNoteBlock.PreviewWidth)
                or nameof(ImageNoteBlock.PreviewHeight)
                or nameof(ImageNoteBlock.LayoutWidth)
                or nameof(ImageNoteBlock.LayoutHeight)
                or nameof(ImageNoteBlock.IsCollapsed)
                or nameof(ImageNoteBlock.DisplayTitle)
                or nameof(ImageNoteBlock.IsRenamingTitle)
                or nameof(ImageNoteBlock.TitleDraft)) return;

        if (block is FormulaNoteBlock
            && e.PropertyName is nameof(FormulaNoteBlock.IsSelected)
                or nameof(FormulaNoteBlock.IsEditing)
                or nameof(FormulaNoteBlock.SourceDraft)
                or nameof(FormulaNoteBlock.IsLatex)) return;

        // A document card's selection, resolved path and availability are view state, not edits.
        if (block is DocumentNoteBlock
            && e.PropertyName is nameof(DocumentNoteBlock.IsSelected)
                or nameof(DocumentNoteBlock.AssetPath)
                or nameof(DocumentNoteBlock.IsAvailable)
                or nameof(DocumentNoteBlock.StatusText)) return;

        NoteMutated?.Invoke(note);
    }

    private void OnNoteChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is NoteDocument note)
        {
            NotePropertyChanged?.Invoke(this, new NotePropertyChangedEventArgs(note, e));
        }
    }

    private sealed class ChangeTrackingSuppression(ActiveNoteEditor editor) : IDisposable
    {
        private ActiveNoteEditor? _editor = editor;

        public void Dispose()
        {
            var editor = Interlocked.Exchange(ref _editor, null);
            editor?.ReleaseChangeTrackingSuppression();
        }
    }
}

public sealed record TextBlockInsertionResult(TextNoteBlock Block, string[] EvictedAssets);
public sealed record TextBlockMutationResult(TextNoteBlock? FocusTarget, string[] EvictedAssets);
public sealed record ImageBlockData(
    string AssetFileName,
    string AssetPath,
    double NaturalWidth,
    double NaturalHeight,
    string? Title = null);
public sealed record ImageInsertionResult(
    NoteDocument Note,
    ImageNoteBlock ImageBlock,
    TextNoteBlock FocusTarget,
    string[] EvictedAssets);
public sealed record ImageDeletionResult(string AssetFileName, string[] EvictedAssets);
public sealed record DocumentInsertionResult(
    NoteDocument Note,
    DocumentNoteBlock Block,
    TextNoteBlock FocusTarget,
    string[] EvictedAssets);
public sealed record DocumentDeletionResult(string AssetFileName, string[] EvictedAssets);
public sealed record TableInsertionResult(TableNoteBlock Table, string[] EvictedAssets);
public sealed record FormulaInsertionResult(
    NoteDocument Note,
    FormulaNoteBlock Block,
    ActiveNoteEditor.NoteUndoRecord InsertionRecord,
    string[] EvictedAssets);
public sealed record ImageResizeCommitResult(string[] EvictedAssets);
public sealed record LinkListBlockInsertionResult(
    NoteDocument Note,
    LinkListNoteBlock Block,
    string[] EvictedAssets);
public sealed record LinkTokenCommitMutationResult(
    IReadOnlyList<NoteLinkItem> AcceptedItems,
    string InvalidDraft);
public sealed record LinkListMutationResult(NoteDocument Note, string[] EvictedAssets);
public sealed record LinkListItemMutationResult(NoteDocument Note, string[] EvictedAssets);
public sealed record LinkListBackspaceMutationResult(
    NoteDocument Note,
    bool BlockDeleted,
    string[] EvictedAssets);

public sealed class NotePropertyChangedEventArgs(NoteDocument note, PropertyChangedEventArgs change) : EventArgs
{
    public NoteDocument Note { get; } = note;
    public PropertyChangedEventArgs Change { get; } = change;
}
