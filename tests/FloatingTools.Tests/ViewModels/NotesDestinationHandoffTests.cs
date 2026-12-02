using System.Collections.ObjectModel;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.Formatting;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Text into Notes through the shared handoff, end to end: the real handoff, the real Notes
/// view model and the application's JSON store, read back by a fresh view model. A Quick Chat
/// answer becomes Notes content without blank paragraphs between its blocks; "Add to Notes"
/// can extend the note opened last (by identity, never replacing anything, one Undo step) or
/// create a new one; plain text keeps its dollars as text.
/// </summary>
public sealed class NotesDestinationHandoffTests : IDisposable
{
    private const string Answer = """

        ## Integrals of rational functions

        The **key rule** is that the logarithm appears for $\frac{1}{x}$:

        $$\int \frac{1}{x}\,dx = \ln|x| + C,\ x \neq 0$$

        - **Linear** denominators give a logarithm.
        - *Quadratic* ones may give $\arctan$.

        1. Split the fraction.
        2. Integrate each part.

        הכלל הזה נכון גם כאשר $x<0$, בזכות הערך המוחלט.

        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", $"notes-handoff-{Guid.NewGuid():N}");

    [Fact]
    public async Task AQuickChatAnswer_BecomesANoteWithoutBlankParagraphs_AndKeepsItsFormatting()
    {
        var (notes, handoff, store) = await CreateAsync();

        var result = await handoff.AddToNotesAsync(Answer, NotesContentKind.Markdown, appendTo: null);

        Assert.True(result.Succeeded, result.Message);
        var note = await ReopenAsync(store, result.Value);
        var texts = note.Blocks.OfType<TextNoteBlock>().ToList();
        Assert.All(texts, text =>
        {
            Assert.DoesNotContain("\n\n", text.Text);                      // no empty paragraph between blocks
            Assert.False(text.Text.StartsWith('\n') || text.Text.EndsWith('\n'), "no leading or trailing empty paragraph");
        });
        Assert.Equal(@"\int \frac{1}{x}\,dx = \ln|x| + C,\ x \neq 0", Assert.Single(note.Blocks.OfType<FormulaNoteBlock>()).Source);
        var english = PlainText(texts[0]);
        Assert.StartsWith("Integrals of rational functions\nThe key rule is that the logarithm appears for ", english);
        var after = PlainText(texts[1]);
        Assert.Equal("• Linear denominators give a logarithm.\n• Quadratic ones may give \u0001.\n1. Split the fraction.\n2. Integrate each part.", after);
        // Inline formulas stay formulas; bold stays bold.
        Assert.Contains(InlineMathText.Parse(texts[0].Text, texts[0].MathInputs, texts[0].MathEscapes), span => span is InlineFormulaSpan { Latex: @"\frac{1}{x}" });
        Assert.Contains(texts[0].Formatting!.Marks, mark => mark.Kind == NoteTextMark.BoldKind);
        // The Hebrew paragraph is its own block, read right to left.
        Assert.StartsWith("הכלל הזה נכון", PlainText(texts[^1]));
        Assert.True(texts[^1].PreserveBoundaryBefore);
    }

    [Fact]
    public async Task AFileImport_KeepsItsBlankLinesBetweenBlocks()
    {
        var result = FloatingTools.App.Notes.Import.MarkdownNoteConverter.Convert("First.\n\nSecond.", new(15, _ => true));

        Assert.Equal("First.\n\nSecond.", Assert.IsType<TextNoteBlock>(Assert.Single(result.Blocks)).Text);
    }

    [Fact]
    public async Task AddingToTheLastOpenedNote_AppendsAtTheEnd_AsOneUndoStep_AndIsSaved()
    {
        var existing = Note("Shopping", "Milk\nBread");
        var (notes, handoff, store) = await CreateAsync(existing);
        var target = handoff.LastOpenedNote;
        Assert.Equal(new NoteHandoffTarget(existing.Id, "Shopping"), target);
        var before = notes.ActiveNote!.Blocks.ToList();

        var result = await handoff.AddToNotesAsync(Answer, NotesContentKind.Markdown, target!.Id);

        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(existing.Id, result.Value);
        Assert.Equal(1, (await store.LoadAsync()).Notes.Count);                   // no new note
        var saved = await ReopenAsync(store, existing.Id);
        Assert.Equal("Milk\nBread", PlainText(Assert.IsType<TextNoteBlock>(saved.Blocks[0])));  // untouched
        Assert.True(saved.Blocks.Count > 2);
        Assert.True(Assert.IsType<TextNoteBlock>(saved.Blocks[1]).PreserveBoundaryBefore);
        Assert.Contains(saved.Blocks, block => block is FormulaNoteBlock);

        Assert.True(notes.CanUndoDocumentOperation);
        await notes.UndoDocumentOperationAsync();
        Assert.Equal(before.Count, notes.ActiveNote!.Blocks.Count);
        Assert.Equal("Milk\nBread", PlainText(Assert.IsType<TextNoteBlock>(Assert.Single(notes.ActiveNote.Blocks))));
        Assert.Single((await ReopenAsync(store, existing.Id)).Blocks);            // the undo is saved too

        Assert.True(notes.CanRedoDocumentOperation);
        await notes.RedoDocumentOperationAsync();
        Assert.Equal(saved.Blocks.Count, notes.ActiveNote.Blocks.Count);
    }

    private const string TableAnswer = """
        Compare the cases:

        | Case | Formula |
        |---|---|
        | **Choose** $r$ of $n$ | $\dbinom{n}{r}$ |
        | סידור | $n!$ |

        That is all.
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AQuickChatTable_IsANotesTable_InANewNoteOrAppended_SavedAndUndoable(bool append)
    {
        var existing = Note("Shopping", "Milk");
        var (notes, handoff, store) = await CreateAsync(existing);

        var result = await handoff.AddToNotesAsync(TableAnswer, NotesContentKind.Markdown, append ? existing.Id : null);

        Assert.True(result.Succeeded, result.Message);
        var saved = await ReopenAsync(store, result.Value);
        var blocks = saved.Blocks.SkipWhile(block => append && block is TextNoteBlock { Text: "Milk" }).ToList();
        Assert.Equal(3, blocks.Count); // text, table, text: no empty paragraph between them
        Assert.Equal("Compare the cases:", PlainText(Assert.IsType<TextNoteBlock>(blocks[0])));
        var table = Assert.IsType<TableNoteBlock>(blocks[1]);
        Assert.True(table.HasHeaderRow);
        Assert.Equal(["Case", "Formula"], table.Rows[0].Cells.Select(PlainText));
        Assert.Equal(@"\dbinom{n}{r}", InlineMathText.Parse(table.Rows[1].Cells[1].Text, table.Rows[1].Cells[1].MathInputs, table.Rows[1].Cells[1].MathEscapes)
            .OfType<InlineFormulaSpan>().Single().Latex);
        Assert.Contains(table.Rows[1].Cells[0].Formatting!.Marks, mark => mark.Kind == NoteTextMark.BoldKind);
        Assert.Equal("סידור", PlainText(table.Rows[2].Cells[0]));
        Assert.Equal("That is all.", PlainText(Assert.IsType<TextNoteBlock>(blocks[2])));

        if (!append) return;
        Assert.Equal("Milk", PlainText(Assert.IsType<TextNoteBlock>(saved.Blocks[0]))); // untouched
        await notes.UndoDocumentOperationAsync();
        Assert.Equal("Milk", PlainText(Assert.IsType<TextNoteBlock>(Assert.Single(notes.ActiveNote!.Blocks))));
    }

    [Fact]
    public async Task TheLastOpenedNote_IsTheOneOpenedLast_NotTheNewestOrMostRecentlyChanged()
    {
        var older = Note("Opened last", "a", updated: DateTimeOffset.Now.AddDays(-5));
        var newer = Note("Changed today", "b", updated: DateTimeOffset.Now);
        var (notes, handoff, _) = await CreateAsync(older, newer, lastOpened: older.Id);

        Assert.Equal(older.Id, handoff.LastOpenedNote!.Id);
        Assert.Equal("Opened last", handoff.LastOpenedNote.Title);

        await notes.SelectNoteCommand.ExecuteAsync(notes.Notes.Single(note => note.Id == newer.Id));
        Assert.Equal(newer.Id, handoff.LastOpenedNote!.Id);
    }

    [Fact]
    public async Task ATemporaryNote_IsNotATarget_TheSavedNoteOpenedBeforeItIs()
    {
        var saved = Note("Saved", "kept");
        var (notes, handoff, _) = await CreateAsync(saved);

        await notes.NewTemporaryNoteCommand.ExecuteAsync(null); // never saved: not something to add to
        Assert.True(notes.IsTemporary);
        Assert.Equal(saved.Id, handoff.LastOpenedNote!.Id);

        await notes.NewNoteCommand.ExecuteAsync(null);           // a new note the user opened is
        Assert.Equal(notes.ActiveNote!.Id, handoff.LastOpenedNote!.Id);
    }

    [Fact]
    public async Task ANoteDeletedAfterTheMenuOpened_IsNotRecreated_AndNothingIsAdded()
    {
        var doomed = Note("Doomed", "x");
        var other = Note("Other", "y");
        var (notes, handoff, store) = await CreateAsync(doomed, other, lastOpened: doomed.Id);
        var target = handoff.LastOpenedNote!;
        await notes.DeleteNoteCommand.ExecuteAsync(notes.Notes.Single(note => note.Id == doomed.Id));

        var result = await handoff.AddToNotesAsync("More text", NotesContentKind.PlainText, target.Id);

        Assert.False(result.Succeeded);
        Assert.Equal(OperationStatus.Unavailable, result.Status);
        var state = await store.LoadAsync();
        Assert.DoesNotContain(state.Notes, note => note.Id == doomed.Id);
        Assert.Equal("y", PlainText(Assert.IsType<TextNoteBlock>(Assert.Single(Assert.Single(state.Notes).Blocks))));
    }

    [Fact]
    public async Task ReadOnlyNotes_OfferNoTarget_AndRefuseToAppend()
    {
        var note = Note("Newer format", "x");
        var notes = new NotesToolViewModel(new MemoryStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id, IsReadOnlyFutureFormat = true }), TimeSpan.Zero);
        await notes.InitializeAsync();

        Assert.Null(notes.LastOpenedNoteTarget);
        var result = await notes.AddToNotesAsync("text", NotesContentKind.PlainText, note.Id);
        Assert.Equal(OperationStatus.Unavailable, result.Status);
        Assert.Equal("x", Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks)).Text);
    }

    [Fact]
    public async Task PlainText_KeepsItsDollarsAsText_WhenAppended()
    {
        var existing = Note("Prices", "List");
        var (_, handoff, store) = await CreateAsync(existing);

        var result = await handoff.AddToNotesAsync("It costs $5 and $10 today.", NotesContentKind.PlainText, existing.Id);

        Assert.True(result.Succeeded, result.Message);
        var appended = Assert.IsType<TextNoteBlock>((await ReopenAsync(store, existing.Id)).Blocks[^1]);
        Assert.Equal("It costs $5 and $10 today.", PlainText(appended));
    }

    [Fact]
    public async Task WithoutAnAppendHandler_OnlyANewNoteIsOffered()
    {
        var (notes, _, _) = await CreateAsync(Note("Any", "x"));
        var handoff = new ApplicationToolHandoff(notes.AddTextNoteAsync, _ => OperationResult<bool>.Success(true), _ => OperationResult<bool>.Success(true));

        Assert.Null(handoff.LastOpenedNote);
        Assert.Equal(OperationStatus.Unavailable, (await handoff.AddToNotesAsync("x", NotesContentKind.PlainText, Guid.NewGuid())).Status);
        Assert.Null(((IToolHandoff)UnavailableToolHandoff.Instance).LastOpenedNote);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<(NotesToolViewModel Notes, ApplicationToolHandoff Handoff, JsonNotesStore Store)> CreateAsync(
        params NoteDocument[] existing) => await CreateAsync(existing, existing.FirstOrDefault()?.Id);

    private async Task<(NotesToolViewModel Notes, ApplicationToolHandoff Handoff, JsonNotesStore Store)> CreateAsync(
        NoteDocument first, NoteDocument second, Guid lastOpened) => await CreateAsync([first, second], lastOpened);

    private async Task<(NotesToolViewModel Notes, ApplicationToolHandoff Handoff, JsonNotesStore Store)> CreateAsync(
        NoteDocument[] existing, Guid? lastOpened)
    {
        var store = new JsonNotesStore(Path.Combine(_directory, "notes.json"));
        if (existing.Length > 0) await store.SaveAsync(new NotesStorageState { Notes = [.. existing], LastOpenedNoteId = lastOpened });
        var notes = new NotesToolViewModel(store, TimeSpan.Zero);
        await notes.InitializeAsync();
        var handoff = new ApplicationToolHandoff(
            notes.AddTextNoteAsync,
            _ => OperationResult<bool>.Success(true),
            _ => OperationResult<bool>.Success(true),
            notes.AddMarkdownNoteAsync,
            (text, kind, id, token) => notes.AddToNotesAsync(text, kind, id, token),
            () => notes.LastOpenedNoteTarget);
        return (notes, handoff, store);
    }

    private static async Task<NoteDocument> ReopenAsync(JsonNotesStore store, Guid id)
    {
        var reopened = new NotesToolViewModel(store, TimeSpan.Zero);
        await reopened.InitializeAsync();
        return Assert.Single(reopened.Notes, note => note.Id == id);
    }

    private static NoteDocument Note(string title, string text, DateTimeOffset? updated = null) => new()
    {
        Id = Guid.NewGuid(),
        Title = title,
        HasManualTitle = true,
        CreatedAt = updated ?? DateTimeOffset.Now,
        UpdatedAt = updated ?? DateTimeOffset.Now,
        Blocks = new ObservableCollection<NoteBlock>([new TextNoteBlock { Text = text }])
    };

    /// <summary>The block's text with each formula as U+0001 (so prose can be compared exactly).</summary>
    private static string PlainText(TextNoteBlock block) =>
        string.Concat(InlineMathText.Parse(block.Text, block.MathInputs, block.MathEscapes).Select(span => span switch
        {
            InlineTextSpan text => text.Text,
            _ => "\u0001"
        }));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class MemoryStore(NotesStorageState state) : INotesStore
    {
        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(state);

        public Task SaveAsync(NotesStorageState saved, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
