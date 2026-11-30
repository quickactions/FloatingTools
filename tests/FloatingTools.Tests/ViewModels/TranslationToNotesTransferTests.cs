using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Operations;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// "Add to Notes" from a Translation entry, end to end: the real entry, the real handoff and
/// the real Notes view model, then the note read back from what was saved. In a note every
/// line break is a paragraph boundary, so the original and its translation must be
/// consecutive paragraphs, never separated by an empty one.
/// </summary>
public sealed class TranslationToNotesTransferTests
{
    [Theory]
    [InlineData("Quick", "מהיר")]          // English → Hebrew, a single word
    [InlineData("מהיר", "Quick")]          // Hebrew → English
    [InlineData("The reader opens large documents faster.", "הקורא פותח מסמכים גדולים מהר יותר.")]
    public async Task TheOriginalAndItsTranslation_AreConsecutiveParagraphs(string original, string translation)
    {
        var context = await CreateAsync(original, translation);

        await context.Entry.AddToNotesCommand.ExecuteAsync(null);

        var block = await ReopenedBlockAsync(context);
        Assert.Equal($"{original}\n{translation}", PlainText(block));
        Assert.DoesNotContain("\n\n", block.Text);
    }

    [Fact]
    public async Task IntentionalParagraphBreaks_InsideEitherText_AreKept()
    {
        const string original = "First paragraph.\n\nSecond paragraph.";
        const string translation = "פסקה ראשונה.\n\nפסקה שנייה.";
        var context = await CreateAsync(original, translation);

        await context.Entry.AddToNotesCommand.ExecuteAsync(null);

        var block = await ReopenedBlockAsync(context);
        Assert.Equal("First paragraph.\n\nSecond paragraph.\nפסקה ראשונה.\n\nפסקה שנייה.", PlainText(block));
    }

    [Fact]
    public async Task SurroundingBlankLines_AreNotCarriedIntoTheNote()
    {
        var context = await CreateAsync("\n\n  Quick  \n\n", "\n מהיר \n\n");

        await context.Entry.AddToNotesCommand.ExecuteAsync(null);

        Assert.Equal("Quick\nמהיר", PlainText(await ReopenedBlockAsync(context)));
    }

    [Fact]
    public async Task EachTransfer_IsANewNote_TheEarlierOneUnchanged()
    {
        var context = await CreateAsync("Quick", "מהיר");
        await context.Entry.AddToNotesCommand.ExecuteAsync(null);
        await context.Entry.AddToNotesCommand.ExecuteAsync(null);

        var notes = (await context.Store.LoadAsync()).Notes.Where(note => note.Blocks.Count > 0).ToArray();
        Assert.Equal(2, notes.Length);
        Assert.All(notes, note => Assert.Equal("Quick\nמהיר", PlainText(Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks)))));
    }

    [Fact]
    public void QuickChat_KeepsItsBlankLineSeparator()
    {
        // A Quick Chat draft is plain text, where a blank line is the usual separator; only
        // Notes, where each line is a paragraph, receives the single break.
        var entry = CreateAsync("Quick", "מהיר").GetAwaiter().GetResult().Entry;

        Assert.Equal("Quick\n\nמהיר", entry.TransferText);
        Assert.Equal("Quick\nמהיר", entry.NotesTransferText);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<Context> CreateAsync(string original, string translation)
    {
        var store = new PersistingNotesStore();
        var notes = new NotesToolViewModel(store, TimeSpan.Zero);
        await notes.InitializeAsync();
        var handoff = new ApplicationToolHandoff(
            notes.AddTextNoteAsync,
            _ => OperationResult<bool>.Success(true),
            _ => OperationResult<bool>.Success(true));
        var service = new RequestRecordingTranslationService
        {
            Answer = request => new TranslationResult(translation, request.SourceLanguage, targetLanguage: request.TargetLanguage)
        };
        var settings = new AppSettings();
        var savedWords = new SavedWordsService(new InMemorySavedWordsStore());
        await savedWords.InitializeAsync();
        var frequentWords = new FrequentWordsService(new InMemoryFrequentWordsStore());
        await frequentWords.InitializeAsync();
        var translationTool = new TranslationToolViewModel(
            service,
            new InMemoryTranslationHistoryStore(),
            new NullClipboardService(),
            savedWords,
            new NullSavedWordsExportService(),
            frequentWords,
            new TestOpenAiConfigurationProvider(),
            appSettings: settings,
            languagePreferences: new LanguagePreferencesService(settings),
            toolHandoff: handoff);
        Assert.True(translationTool.ReceiveText(original).Succeeded);
        await translationTool.SendCommand.ExecuteAsync(null);
        return new Context(Assert.Single(translationTool.Items), store);
    }

    /// <summary>The transferred note's only block, read by a fresh Notes view model from what was saved.</summary>
    private static async Task<TextNoteBlock> ReopenedBlockAsync(Context context)
    {
        var reopened = new NotesToolViewModel(context.Store, TimeSpan.Zero);
        await reopened.InitializeAsync();
        var state = await context.Store.LoadAsync();
        var note = Assert.Single(state.Notes, candidate => candidate.Blocks.Count > 0);
        Assert.False(note.IsTemporary);
        return Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks)); // no extra empty blocks
    }

    private static string PlainText(TextNoteBlock block) =>
        string.Concat(InlineMathText.Parse(block.Text, escapes: block.MathEscapes).Select(span => span switch
        {
            InlineTextSpan text => text.Text,
            _ => throw new Xunit.Sdk.XunitException("The transferred text must not contain formulas.")
        }));

    private sealed record Context(TranslationEntryViewModel Entry, PersistingNotesStore Store);

    /// <summary>The application's own JSON store, on a temporary file: reopening reads the saved format.</summary>
    private sealed class PersistingNotesStore : INotesStore
    {
        private readonly JsonNotesStore _store = new(Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", $"notes-{Guid.NewGuid():N}", "notes.json"));

        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => _store.LoadAsync(cancellationToken);

        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default) => _store.SaveAsync(state, cancellationToken);
    }
}
