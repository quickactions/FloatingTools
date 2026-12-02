using System.Globalization;
using System.Runtime.CompilerServices;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;

namespace FloatingTools.Tests.ViewModels;

/// <summary>
/// Deleting items in every tool as one reversible action: Undo brings back the same items
/// (identity, content, dates, place), Redo deletes them again, a conflicting restore is refused
/// without overwriting, and a failed save changes nothing. Fake AI only.
/// </summary>
public sealed class ItemDeletionUndoTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ Notes

    [Fact]
    public async Task Notes_BulkDelete_IsOneActionAndUndoRestoresIdentityContentDatesAndOrder()
    {
        var (viewModel, store, history) = await CreateNotesAsync(5);
        var before = viewModel.Notes.ToList();
        var targets = new[] { before[1], before[3] };
        var created = targets.Select(note => note.CreatedAt).ToList();

        var deleted = await viewModel.DeleteNotesAsync(targets);

        Assert.Equal(2, deleted);
        Assert.Equal(1, history.UndoCount(HistoryContext.Notes));
        Assert.Equal("2 notes deleted", history.UndoDescription(HistoryContext.Notes));
        Assert.Equal(3, store.State.Notes.Count);
        Assert.DoesNotContain(store.State.Notes, note => targets.Any(target => target.Id == note.Id));

        var undone = await history.UndoAsync(HistoryContext.Notes);

        Assert.True(undone.Succeeded, undone.Message);
        Assert.Equal(before.Select(note => note.Id), viewModel.Notes.Select(note => note.Id));
        Assert.Same(targets[0], viewModel.Notes[1]); // the same note object: blocks, formatting and undo history intact
        Assert.Equal(created, targets.Select(note => note.CreatedAt));
        Assert.Equal("Text 1", TextOf(viewModel.Notes[1]));
        Assert.Equal(5, store.State.Notes.Count);
        Assert.Equal(before.Select(note => note.Id), store.State.Notes.Select(note => note.Id));

        var redone = await history.RedoAsync(HistoryContext.Notes);
        Assert.True(redone.Succeeded);
        Assert.Equal(3, viewModel.Notes.Count);
    }

    [Fact]
    public async Task Notes_DeletingTheOpenNote_UndoOpensItAgain()
    {
        var (viewModel, _, history) = await CreateNotesAsync(3);
        var open = viewModel.Notes[2];
        viewModel.SelectNoteCommand.Execute(open);
        Assert.Same(open, viewModel.ActiveNote);

        await viewModel.DeleteNotesAsync([open]);
        Assert.NotSame(open, viewModel.ActiveNote);

        await history.UndoAsync(HistoryContext.Notes);
        Assert.Same(open, viewModel.ActiveNote);
    }

    [Fact]
    public async Task Notes_SaveFailure_DeletesNothingAndSaysSo()
    {
        var (viewModel, store, history) = await CreateNotesAsync(3);
        var changes = new List<HistoryChange>();
        history.Changed += (_, change) => changes.Add(change);
        store.FailSaves = true;

        var deleted = await viewModel.DeleteNotesAsync([viewModel.Notes[0]]);

        Assert.Equal(0, deleted);
        Assert.Equal(3, viewModel.Notes.Count);
        Assert.False(history.CanUndo(HistoryContext.Notes));
        Assert.Equal(HistoryChangeKind.Failed, Assert.Single(changes).Kind);
    }

    [Fact]
    public async Task Notes_RestoreSaveFailure_IsReportedAndTheDeletionStaysUndoable()
    {
        var (viewModel, store, history) = await CreateNotesAsync(3);
        await viewModel.DeleteNotesAsync([viewModel.Notes[0]]);
        store.FailSaves = true;

        var result = await history.UndoAsync(HistoryContext.Notes);

        Assert.Equal(HistoryOutcome.Failed, result.Outcome);
        Assert.Equal(2, viewModel.Notes.Count);
        Assert.True(history.CanUndo(HistoryContext.Notes));
        store.FailSaves = false;
        Assert.True((await history.UndoAsync(HistoryContext.Notes)).Succeeded);
        Assert.Equal(3, viewModel.Notes.Count);
    }

    [Fact]
    public async Task Notes_DeletedNotes_AreRetainedUntilReleased()
    {
        var (viewModel, _, history) = await CreateNotesAsync(2);
        var note = viewModel.Notes[0];

        await viewModel.DeleteNotesAsync([note]);
        Assert.Contains(note, viewModel.RetainedDeletedNotes);

        await history.ReleaseAllAsync();
        Assert.DoesNotContain(note, viewModel.RetainedDeletedNotes);
    }

    [Fact]
    public async Task Notes_DeleteCommand_UsesTheSameUndoablePath()
    {
        var (viewModel, _, history) = await CreateNotesAsync(2);

        await viewModel.DeleteNoteCommand.ExecuteAsync(viewModel.Notes[0]);

        Assert.Equal("Note deleted", history.UndoDescription(HistoryContext.Notes));
        Assert.Single(viewModel.Notes);
    }

    [Fact]
    public async Task Notes_SelectionDelete_DeletesOnlyTheShownSelection()
    {
        var (viewModel, _, history) = await CreateNotesAsync(4);
        var selection = viewModel.NoteSelection;
        selection.SelectAll();
        viewModel.SearchQuery = "Title 2";
        Assert.Equal(1, selection.Count); // the others are hidden by the search: deselected

        var deleted = await selection.DeleteSelectedAsync();

        Assert.Equal(1, deleted);
        Assert.Equal(3, viewModel.Notes.Count);
        Assert.Equal("Note deleted", history.UndoDescription(HistoryContext.Notes));
    }

    // ------------------------------------------------------------------ Translation

    [Fact]
    public async Task Translation_BulkDelete_AndUndo_RestoreTheSameEntries()
    {
        var (viewModel, store, history) = await CreateTranslationAsync(4);
        var before = viewModel.Items.Select(item => item.Entry).ToList();

        var deleted = viewModel.DeleteEntries([viewModel.Items[0], viewModel.Items[2]]);

        Assert.Equal(2, deleted);
        Assert.Equal("2 translations deleted", history.UndoDescription(HistoryContext.Translation));
        Assert.Equal(2, (await store.LoadAsync()).Count);

        Assert.True((await history.UndoAsync(HistoryContext.Translation)).Succeeded);
        var restored = await store.LoadAsync();
        Assert.Equal(before.Select(entry => entry.Id), restored.Select(entry => entry.Id));
        Assert.Equal(before.Select(entry => entry.CreatedAt), restored.Select(entry => entry.CreatedAt));
        Assert.Equal(before.Select(entry => entry.Id), viewModel.Items.Select(item => item.Entry.Id));

        Assert.True((await history.RedoAsync(HistoryContext.Translation)).Succeeded);
        Assert.Equal(2, viewModel.Items.Count);
    }

    [Fact]
    public async Task Translation_ClearHistory_IsUndoable()
    {
        var (viewModel, store, history) = await CreateTranslationAsync(3);

        viewModel.ClearHistoryCommand.Execute(null);

        Assert.Empty(viewModel.Items);
        Assert.Equal("Translation history cleared", history.UndoDescription(HistoryContext.Translation));
        await history.UndoAsync(HistoryContext.Translation);
        Assert.Equal(3, viewModel.Items.Count);
        Assert.Equal(3, (await store.LoadAsync()).Count);
    }

    [Fact]
    public async Task Translation_RestoreThatWouldOverwrite_IsRefused()
    {
        var (viewModel, store, history) = await CreateTranslationAsync(2);
        var entry = viewModel.Items[0].Entry;
        viewModel.DeleteEntries([viewModel.Items[0]]);
        // The same entry came back another way (another window, a sync): never overwritten.
        await store.AddOrUpdateAsync(entry);

        var result = await history.UndoAsync(HistoryContext.Translation);

        Assert.Equal(HistoryOutcome.Conflict, result.Outcome);
        Assert.Single(viewModel.Items);                                    // nothing restored
        Assert.Single(await store.LoadAsync(), saved => saved.Id == entry.Id); // and not duplicated
    }

    // ------------------------------------------------------------------ Calendar

    [Fact]
    public async Task Calendar_DeleteEvent_UndoRestoresItAtItsPlace()
    {
        var today = new DateOnly(2026, 12, 2);
        var entries = new[] { Event(today, "Dentist"), Event(today, "Call Dana"), Event(today.AddDays(1), "Train") };
        var (viewModel, history) = await CreateCalendarAsync(today, entries);

        Assert.True(await viewModel.DeleteEventByIdAsync(entries[0].Id));
        Assert.DoesNotContain(viewModel.EventEntries, item => item.Id == entries[0].Id);
        Assert.Equal("Event deleted", history.UndoDescription(HistoryContext.Calendar));

        Assert.True((await history.UndoAsync(HistoryContext.Calendar)).Succeeded);
        var restored = Assert.Single(viewModel.EventEntries, item => item.Id == entries[0].Id);
        Assert.Equal(("Dentist", today), (restored.Text, restored.Date));
        Assert.Equal(entries.Select(entry => entry.Id), viewModel.EventEntries.Select(item => item.Id));

        Assert.True((await history.RedoAsync(HistoryContext.Calendar)).Succeeded);
        Assert.Equal(2, viewModel.EventEntries.Count);
    }

    [Fact]
    public async Task Calendar_DeleteUnknownEvent_DoesNothing()
    {
        var (viewModel, history) = await CreateCalendarAsync(new DateOnly(2026, 12, 2), []);

        Assert.False(await viewModel.DeleteEventByIdAsync(Guid.NewGuid()));
        Assert.False(history.CanUndo(HistoryContext.Calendar));
    }

    // ------------------------------------------------------------------ Quick Chat

    [Fact]
    public async Task QuickChat_BulkDelete_RetainsFilesUntilFinal_AndUndoRestoresTheChats()
    {
        var (viewModel, history, library) = await CreateQuickChatAsync("Alpha", "Beta", "Gamma");
        var ids = viewModel.Conversations.Select(item => item.Id).ToList();
        var targets = ids.Take(2).ToList();

        var deleted = await viewModel.DeleteConversationsAsync(targets);

        Assert.Equal(2, deleted);
        Assert.Equal("2 chats deleted", history.UndoDescription(HistoryContext.QuickChat));
        Assert.Single(viewModel.Conversations);
        Assert.All(targets, id => Assert.True(File.Exists(library.RetainedPath(id)), "kept for Undo"));

        Assert.True((await history.UndoAsync(HistoryContext.QuickChat)).Succeeded);
        Assert.Equal(ids.Order(), viewModel.Conversations.Select(item => item.Id).Order());
        Assert.All(targets, id => Assert.False(File.Exists(library.RetainedPath(id))));

        Assert.True((await history.RedoAsync(HistoryContext.QuickChat)).Succeeded);
        await history.ReleaseAllAsync();
        Assert.All(targets, id =>
        {
            Assert.False(File.Exists(library.RetainedPath(id)));
            Assert.False(File.Exists(library.ConversationPath(id)));
        });
    }

    [Fact]
    public async Task QuickChat_RetainedFilesLeftByACrash_AreRemovedAtStartup()
    {
        var (viewModel, history, library) = await CreateQuickChatAsync("Alpha", "Beta");
        var target = viewModel.Conversations[0].Id;
        await viewModel.DeleteConversationsAsync([target]);
        Assert.True(File.Exists(library.RetainedPath(target)));

        // No release: the app ended without finishing. The next start removes the leftover.
        var images = new LocalQuickChatImageStore(Path.Combine(_directory, "assets"));
        var next = new ActiveQuickChatConversation(library, new EchoAi(), images, publishInterval: TimeSpan.Zero);
        await next.InitializeAsync();

        Assert.False(File.Exists(library.RetainedPath(target)));
        Assert.DoesNotContain(next.Conversations, summary => summary.Id == target);
    }

    // ------------------------------------------------------------------ operations

    [Fact]
    public async Task Operations_Delete_RequiresApproval()
    {
        var (notes, _, history) = await CreateNotesAsync(2);
        var operations = new ItemOperations(history, notes, null, null, null);
        var request = new ItemDeletionRequest(ItemKind.Note, [notes.Notes[0].Id]);

        var refused = await operations.DeleteAsync(request);

        Assert.False(refused.Succeeded);
        Assert.Equal("approval-unavailable", refused.FailureCode);
        Assert.Equal(2, notes.Notes.Count);

        var declined = await new ItemOperations(history, notes, null, null, null) { Approver = new Approver(false) }.DeleteAsync(request);
        Assert.Equal(OperationStatus.Cancelled, declined.Status);
        Assert.Equal(2, notes.Notes.Count);

        var approver = new Approver(true);
        var approved = await new ItemOperations(history, notes, null, null, null) { Approver = approver }.DeleteAsync(request);
        Assert.True(approved.Succeeded);
        Assert.Equal(1, approved.Value);
        Assert.Equal(["Title 0"], approver.Seen!.Titles);
        Assert.True((await operations.UndoAsync(HistoryContext.Notes)).Succeeded);
        Assert.Equal(2, notes.Notes.Count);
    }

    [Fact]
    public async Task Operations_Preview_ValidatesTheRequest()
    {
        var (notes, _, history) = await CreateNotesAsync(1);
        var operations = new ItemOperations(history, notes, null, null, null);

        Assert.Equal(OperationStatus.InvalidInput, operations.Preview(new ItemDeletionRequest(ItemKind.Note, [])).Status);
        Assert.Equal(OperationStatus.NothingFound, operations.Preview(new ItemDeletionRequest(ItemKind.Note, [Guid.NewGuid()])).Status);
        Assert.Equal(OperationStatus.Unavailable, operations.Preview(new ItemDeletionRequest(ItemKind.Chat, [Guid.NewGuid()])).Status);
        Assert.Equal(OperationStatus.InvalidInput, operations.Preview(new ItemDeletionRequest(ItemKind.Note,
            Enumerable.Range(0, ItemOperations.MaximumItemsPerRequest + 1).Select(_ => Guid.NewGuid()).ToList())).Status);
        var history2 = operations.ReadHistory();
        Assert.Equal(Enum.GetValues<HistoryContext>().Length, history2.Count);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<(NotesToolViewModel ViewModel, MemoryNotesStore Store, ApplicationHistory History)> CreateNotesAsync(int count)
    {
        var start = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var notes = Enumerable.Range(0, count).Select(index =>
        {
            var note = new NoteDocument
            {
                Id = Guid.NewGuid(),
                Title = $"Title {index}",
                HasManualTitle = true,
                CreatedAt = start.AddDays(-index),
                // Newest first in the list: index 0 is the most recent.
                UpdatedAt = start.AddHours(-index)
            };
            note.Blocks.Add(new TextNoteBlock { Text = $"Text {index}" });
            return note;
        }).ToList();
        var store = new MemoryNotesStore(new NotesStorageState { Notes = notes, LastOpenedNoteId = notes[0].Id });
        var viewModel = new NotesToolViewModel(store, TimeSpan.Zero);
        await viewModel.InitializeAsync();
        var history = new ApplicationHistory();
        viewModel.History = history;
        return (viewModel, store, history);
    }

    private static string TextOf(NoteDocument note) =>
        string.Join("\n", note.Blocks.OfType<TextNoteBlock>().Select(block => block.Text));

    private static async Task<(TranslationToolViewModel ViewModel, InMemoryTranslationHistoryStore Store, ApplicationHistory History)> CreateTranslationAsync(int count)
    {
        var store = new InMemoryTranslationHistoryStore();
        var start = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < count; index++)
        {
            await store.AddOrUpdateAsync(new TranslationEntry
            {
                Id = Guid.NewGuid(),
                SourceText = $"word {index}",
                Result = new TranslationResult($"מילה {index}", detectedLanguage: "en", provider: "Test", targetLanguage: "he"),
                CreatedAt = start.AddMinutes(index),
                LastUsedAt = start.AddMinutes(index)
            });
        }

        var viewModel = new TranslationToolViewModel(new UnconfiguredTranslationService(), store, new NullClipboardService());
        await viewModel.LoadHistoryAsync();
        var history = new ApplicationHistory();
        viewModel.History = history;
        return (viewModel, store, history);
    }

    private static CalendarEntry Event(DateOnly date, string text) => new() { Id = Guid.NewGuid(), Date = date, Text = text };

    private static async Task<(CalendarToolViewModel ViewModel, ApplicationHistory History)> CreateCalendarAsync(DateOnly today, IReadOnlyList<CalendarEntry> entries)
    {
        var viewModel = new CalendarToolViewModel(
            new CalendarSettings { Language = CalendarLanguageMode.English, DefaultView = CalendarView.Month, FirstDayOfWeek = FirstDayOfWeekMode.Sunday },
            new CalendarLanguageResolver(() => new CultureInfo("en-US")),
            new NoHolidays(),
            todayProvider: () => today,
            systemCulture: new CultureInfo("en-US"),
            calendarStore: new MemoryCalendarStore(entries));
        await viewModel.InitializeAsync();
        var history = new ApplicationHistory();
        viewModel.History = history;
        return (viewModel, history);
    }

    private async Task<(QuickChatViewModel ViewModel, ApplicationHistory History, JsonQuickChatLibrary Library)> CreateQuickChatAsync(params string[] questions)
    {
        var library = new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName));
        var images = new LocalQuickChatImageStore(Path.Combine(_directory, "assets"));
        var seed = new ActiveQuickChatConversation(library, new EchoAi(), images, publishInterval: TimeSpan.Zero);
        await seed.InitializeAsync();
        for (var index = 0; index < questions.Length; index++)
        {
            if (index > 0) await seed.NewChatAsync();
            await seed.SendAsync(questions[index]);
        }

        await seed.PrepareForExitAsync();
        var viewModel = new QuickChatViewModel(
            new ActiveQuickChatConversation(library, new EchoAi(), images, publishInterval: TimeSpan.Zero),
            images,
            dispatcher: new QuickChatSettingsViewModelTests.ImmediateDispatcher());
        await viewModel.InitializeAsync();
        var history = new ApplicationHistory();
        viewModel.History = history;
        return (viewModel, history, library);
    }

    private sealed class MemoryNotesStore(NotesStorageState initial) : INotesStore
    {
        public NotesStorageState State { get; private set; } = Copy(initial);

        public bool FailSaves { get; set; }

        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Copy(State));

        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default)
        {
            if (FailSaves) throw new IOException("The disk is full.");
            State = Copy(state);
            return Task.CompletedTask;
        }

        // The list is copied (what was saved), the notes are shared: enough to see what was written.
        private static NotesStorageState Copy(NotesStorageState state) =>
            new() { Notes = [.. state.Notes], LastOpenedNoteId = state.LastOpenedNoteId };
    }

    private sealed class MemoryCalendarStore(IReadOnlyList<CalendarEntry> entries) : ICalendarStore
    {
        private CalendarState _state = new() { Entries = entries.ToList() };

        public Task<CalendarState> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new CalendarState { Entries = _state.Entries.ToList() });

        public Task SaveAsync(CalendarState state, CancellationToken cancellationToken = default)
        {
            _state = new CalendarState { Entries = state.Entries.ToList() };
            return Task.CompletedTask;
        }
    }

    private sealed class NoHolidays : IHolidayProvider
    {
        public IReadOnlyList<CalendarHoliday> GetHolidays(DateOnly date) => [];
    }

    private sealed class Approver(bool approve) : IItemDeletionApprover
    {
        public ItemDeletionPreview? Seen { get; private set; }

        public Task<bool> ApproveAsync(ItemDeletionPreview preview, CancellationToken cancellationToken = default)
        {
            Seen = preview;
            return Task.FromResult(approve);
        }
    }

    private sealed class EchoAi : IQuickChatAiService
    {
        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Started)
            {
                Route = new AiRoute(AiPurpose.QuickChat, AiProviderId.OpenAI, "fake-model")
            };
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.TextDelta, "An answer.");
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed);
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
