using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Operations;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// The commit itself, through the dispatcher and the real stores. Calendar: the production
/// <see cref="JsonCalendarStore"/> is paused after its temporary file is complete and before it
/// replaces the calendar; a step revoked there changes nothing. Translation: once the result is in
/// the history, a step revoked in what follows is still reported as having saved it; revoked before,
/// it saves nothing. Gates, no sleeps; files in a temporary folder; nothing is sent anywhere.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private const string OwnersEvent = "Owner's event";
    private const string StepsEvent = "Synthetic event";

    /// <summary>The real Calendar on the real store in a temporary folder, with the owner's event already saved.</summary>
    private sealed class CalendarFile : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

        public Gate Gate { get; } = new();

        public World World { get; private set; } = null!;

        public RealTools Tools { get; private set; } = null!;

        public string FilePath => Path.Combine(_folder, JsonCalendarStore.StorageFileName);

        public byte[] Bytes => File.ReadAllBytes(FilePath);

        public bool HasTemporaryFile => File.Exists(FilePath + ".tmp");

        public string[] Texts => [.. Tools.Calendar.EventEntries.Select(entry => entry.Text)];

        public async Task<string[]> SavedTextsAsync() => [.. (await new JsonCalendarStore(FilePath).LoadAsync()).Entries.Select(entry => entry.Text)];

        public static async Task<CalendarFile> CreateAsync()
        {
            var file = new CalendarFile();
            var store = new JsonCalendarStore(file.FilePath, async (path, json, token) =>
            {
                await JsonCalendarStore.WriteTemporaryAsync(path, json, token);
                await file.Gate.PassAsync();
            });
            (file.World, file.Tools) = await RealWorkspaceWorldAsync(calendarStore: store);
            AnswerApprovals(file.World, ControllerApprovalAnswer.AllowOnce);
            Assert.True((await file.Tools.Calendar.AddEventAsync(new DateOnly(2026, 12, 10), OwnersEvent)).Succeeded);
            return file;
        }

        public async Task<ControllerResponse> AddAsync()
        {
            using (OwnerInstruction(World))
                return await World.Run(ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", StepsEvent), AiMenu);
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    private static void Restore(World world, string revocation)
    {
        if (revocation == "control") world.Enabled = true;
        if (revocation == "permission") world.Permissions.Set(ControllerPermissionCategory.ItemCreate, ControllerPermissionPolicy.Ask);
    }

    // ------------------------------------------------------------------ Calendar: add

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task AddingAnEvent_RevokedOnceItsFileIsWrittenButNotYetReplaced_ChangesNothing(string revocation)
    {
        using var calendar = await CalendarFile.CreateAsync();
        var before = calendar.Bytes;
        var steps = calendar.World.History.UndoCount(HistoryContext.Calendar);

        var response = await RunPausedAsync(calendar.World, calendar.Gate, revocation, ControllerOperations.CalendarAddEvent,
            new CalendarEventArguments("2026-12-20", StepsEvent),
            whilePaused: () => Assert.True(calendar.HasTemporaryFile)); // it is the replacement that is still to come

        Assert.Equal("cancelled", response.Code);
        Assert.False(response.Changed);
        Assert.Null(response.Inverse); // no receipt
        Assert.Equal(before, calendar.Bytes);
        Assert.Equal([OwnersEvent], calendar.Texts);
        Assert.Equal(steps, calendar.World.History.UndoCount(HistoryContext.Calendar));
        Assert.False(calendar.HasTemporaryFile);

        // Nothing is left locked or half done: the next one works.
        Restore(calendar.World, revocation);
        Assert.Equal(ControllerStatus.Succeeded, (await calendar.AddAsync()).Status);
        Assert.Equal([OwnersEvent, StepsEvent], await calendar.SavedTextsAsync());
    }

    [Fact]
    public async Task AddingAnEvent_StillAuthorizedAtTheReplacement_AddsIt_WithAReceipt()
    {
        using var calendar = await CalendarFile.CreateAsync();

        var response = await RunPausedAsync(calendar.World, calendar.Gate, null, ControllerOperations.CalendarAddEvent,
            new CalendarEventArguments("2026-12-20", StepsEvent));

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Equal(ControllerOperations.HistoryUndo, response.Inverse?.Operation);
        Assert.Equal([OwnersEvent, StepsEvent], calendar.Texts);
        Assert.Equal([OwnersEvent, StepsEvent], await calendar.SavedTextsAsync());
    }

    [Fact]
    public async Task AddingAnEvent_RevokedRightAfterTheReplacement_IsReportedAsDone_AndTheNextStepIsNotRun()
    {
        using var calendar = await CalendarFile.CreateAsync();
        // Raised once the event is saved and in the calendar.
        calendar.Tools.Calendar.EntryVisibilityRequested += _ => calendar.World.Enabled = false;
        var batch = new ParsedBatch([
            new ParsedControllerRequest("s1", ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-20", StepsEvent)),
            new ParsedControllerRequest("s2", ControllerOperations.CalendarAddEvent, new CalendarEventArguments("2026-12-21", "Never added")),
        ], null);

        ControllerResponse response;
        using (OwnerInstruction(calendar.World)) response = await calendar.World.RunBatch(batch, AiMenu);

        Assert.True(response.Changed);
        Assert.Equal(ControllerStatus.Succeeded, response.Steps![0].Status);
        Assert.True(response.Steps[0].Changed);
        Assert.NotNull(response.Steps[0].Inverse);
        Assert.Equal(ControllerStatus.Denied, response.Steps[1].Status);
        Assert.False(response.Steps[1].Changed);
        Assert.Equal([OwnersEvent, StepsEvent], await calendar.SavedTextsAsync());
    }

    // ------------------------------------------------------------------ Calendar: a receipt's Undo

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task AReceiptsUndo_RevokedOnceItsFileIsWrittenButNotYetReplaced_ChangesNothing_AndTheReceiptStillWorks(string revocation)
    {
        using var calendar = await CalendarFile.CreateAsync();
        var added = await calendar.AddAsync();
        var before = calendar.Bytes;
        var undo = FromInverse(added.Inverse!);

        var response = await RunPausedAsync(calendar.World, calendar.Gate, revocation, undo.Operation, undo.Arguments!,
            whilePaused: () => Assert.True(calendar.HasTemporaryFile));

        Assert.Equal("cancelled", response.Code);
        Assert.False(response.Changed);
        Assert.Equal(before, calendar.Bytes);
        Assert.Equal([OwnersEvent, StepsEvent], calendar.Texts);
        Assert.Equal(0, calendar.World.History.RedoCount(HistoryContext.Calendar));
        Assert.False(calendar.HasTemporaryFile);

        // The same receipt, used again once allowed.
        Restore(calendar.World, revocation);
        ControllerResponse again;
        using (OwnerInstruction(calendar.World)) again = await RunInverse(calendar.World, added.Inverse!, AiMenu);
        Assert.Equal(ControllerStatus.Succeeded, again.Status);
        Assert.Equal([OwnersEvent], calendar.Texts);
        Assert.Equal([OwnersEvent], await calendar.SavedTextsAsync());
    }

    [Fact]
    public async Task AReceiptsUndo_RevokedRightAfterTheReplacement_IsReportedAsDone()
    {
        using var calendar = await CalendarFile.CreateAsync();
        var added = await calendar.AddAsync();
        calendar.World.History.Changed += (_, change) =>
        {
            if (change.Kind == HistoryChangeKind.Undone) calendar.World.CancelRunning();
        };

        ControllerResponse response;
        using (OwnerInstruction(calendar.World)) response = await RunInverse(calendar.World, added.Inverse!, AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal([OwnersEvent], await calendar.SavedTextsAsync());
    }

    // ------------------------------------------------------------------ Calendar: the owner's own saves

    [Fact]
    public async Task TheOwnersOwnSave_IsNotAskedForAuthority()
    {
        using var calendar = await CalendarFile.CreateAsync();
        calendar.World.Enabled = false;
        calendar.Gate.Arm();
        var adding = calendar.Tools.Calendar.AddEventAsync(new DateOnly(2026, 12, 11), "Owner's second event");
        await calendar.Gate.Entered.WaitAsync(GatePatience);
        calendar.World.CancelRunning();
        calendar.Gate.Release();

        Assert.True((await adding.WaitAsync(GatePatience)).Succeeded);
        Assert.Equal([OwnersEvent, "Owner's second event"], await calendar.SavedTextsAsync());
        Assert.True((await calendar.World.History.UndoAsync(HistoryContext.Calendar)).Succeeded);
        Assert.Equal([OwnersEvent], await calendar.SavedTextsAsync());
    }

    // ------------------------------------------------------------------ Translation

    private const string Translated = "[he] Synthetic";

    private sealed class TranslationWorld : IDisposable
    {
        private readonly TestAi _ai = TestAi.NoNetwork();

        public World World { get; private set; } = null!;

        public RealTools Tools { get; private set; } = null!;

        public TranslationToolViewModel Translation { get; private set; } = null!;

        public RequestRecordingTranslationService Service { get; } = new();

        public GatedHistory History { get; } = new();

        /// <summary>What follows the save: the frequent words' own record.</summary>
        public GatedFrequentWords Frequent { get; } = new();

        public static async Task<TranslationWorld> CreateAsync()
        {
            var result = new TranslationWorld();
            var savedWords = new SavedWordsService(new InMemorySavedWordsStore());
            await savedWords.InitializeAsync();
            result.Translation = new TranslationToolViewModel(result.Service, result.History, new NoClipboard(), savedWords,
                new NullSavedWordsExportService(), result.Frequent);
            var ai = new AiOperations(result._ai.Client, result._ai.Settings, new FailingStore(), result._ai.Routing);
            (result.World, result.Tools) = await RealWorkspaceWorldAsync(translation: result.Translation, ai: ai);
            AnswerApprovals(result.World, ControllerApprovalAnswer.AllowOnce);
            return result;
        }

        public async Task<int> SavedAsync() => (await History.LoadAsync()).Count;

        public void Dispose() => _ai.Dispose();
    }

    private static readonly TranslateArguments Translate = new("Synthetic", "he");

    private static void AssertNotDisclosed(ControllerResponse response) =>
        Assert.DoesNotContain(Translated, System.Text.Json.JsonSerializer.Serialize(response, ControllerProtocol.Json), StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task ATranslation_RevokedAfterItWasSaved_IsReportedAsSaved(string revocation)
    {
        using var t = await TranslationWorld.CreateAsync();

        var response = await RunPausedAsync(t.World, t.Frequent.Gate, revocation, ControllerOperations.TranslationTranslate, Translate);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal(ControllerPersistence.Saved, response.Persistence);
        AssertNotDisclosed(response);
        Assert.Equal(1, await t.SavedAsync());
        Assert.Equal(Translated, Assert.Single(t.Translation.Items).MainTranslation);
    }

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task ATranslation_RevokedBeforeItsSaveReturned_ButSaved_IsReportedAsSaved(string revocation)
    {
        using var t = await TranslationWorld.CreateAsync();

        var response = await RunPausedAsync(t.World, t.History.AfterSaving, revocation, ControllerOperations.TranslationTranslate, Translate);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal(ControllerPersistence.Saved, response.Persistence);
        Assert.Equal(1, await t.SavedAsync());
    }

    [Fact]
    public async Task ATranslation_SavedButSupersededByTheOwnersNextOne_IsReportedAsSaved()
    {
        using var t = await TranslationWorld.CreateAsync();

        var response = await RunPausedAsync(t.World, t.History.AfterSaving, null, ControllerOperations.TranslationTranslate, Translate,
            whilePaused: () =>
            {
                t.Translation.InputText = "Owner's text";
                _ = t.Translation.TranslateComposerAsync("he");
            });

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Contains(await t.History.LoadAsync(), entry => entry.SourceText == "Synthetic");
    }

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task ABatch_RevokedAfterItsTranslationWasSaved_ReportsIt_AndRunsNoFurtherStep(string revocation)
    {
        using var t = await TranslationWorld.CreateAsync();
        var note = t.Tools.Notes.Notes.Single(item => item.Title == "Synthetic 1");
        var batch = new ParsedBatch([
            new ParsedControllerRequest("s1", ControllerOperations.TranslationTranslate, Translate),
            new ParsedControllerRequest("s2", ControllerOperations.NotesAppend, new NoteAppendArguments(ControllerNoteTarget.Title, "Synthetic 1", TextFromStep: 1)),
        ], null);

        var response = await RunPausedAsync(t.World, t.Frequent.Gate, revocation, ControllerOperations.BatchRun, batch);

        Assert.NotEqual(ControllerStatus.Succeeded, response.Status);
        Assert.True(response.Changed);
        Assert.Equal(ControllerPersistence.Saved, response.Persistence);
        Assert.Equal(2, response.Steps!.Count);
        Assert.Equal(ControllerStatus.Succeeded, response.Steps[0].Status);
        Assert.True(response.Steps[0].Changed);
        Assert.Equal(ControllerStatus.Denied, response.Steps[1].Status);
        Assert.False(response.Steps[1].Changed);
        Assert.Equal("Synthetic text 1", TextOf(note));
        AssertNotDisclosed(response);
    }

    [Fact]
    public async Task ABatch_StillAuthorized_HandsTheTranslationToItsNextStep()
    {
        using var t = await TranslationWorld.CreateAsync();
        var batch = new ParsedBatch([
            new ParsedControllerRequest("s1", ControllerOperations.TranslationTranslate, Translate),
            new ParsedControllerRequest("s2", ControllerOperations.NotesAppend, new NoteAppendArguments(ControllerNoteTarget.Title, "Synthetic 1", TextFromStep: 1)),
        ], null);

        var response = await RunPausedAsync(t.World, t.Frequent.Gate, null, ControllerOperations.BatchRun, batch);

        Assert.Equal(ControllerStatus.Succeeded, response.Status);
        Assert.Contains(Translated, TextOf(t.Tools.Notes.Notes.Single(item => item.Title == "Synthetic 1")), StringComparison.Ordinal);
        AssertNotDisclosed(response);
    }

    [Theory]
    [MemberData(nameof(Revocations))]
    public async Task ATranslation_RevokedWhileTheProviderAnswers_SavesNothing(string revocation)
    {
        using var t = await TranslationWorld.CreateAsync();
        var gate = new Gate();
        // The answer arrives although the request was cancelled: only FloatingTools itself can refuse to keep it.
        t.Service.IgnoreCancellation = true;
        t.Service.BeforeAnswering = gate.PassAsync;

        var response = await RunPausedAsync(t.World, gate, revocation, ControllerOperations.TranslationTranslate, Translate);

        Assert.Equal("cancelled", response.Code);
        Assert.False(response.Changed);
        Assert.Equal(0, await t.SavedAsync());
        Assert.Empty(t.Translation.Items);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("control")]
    [InlineData("instruction")]
    [InlineData("cancel")]
    public async Task AnAmbiguousText_IsSavedWithoutATranslation_AndReportedSo(string? revocation)
    {
        using var t = await TranslationWorld.CreateAsync();
        t.Service.Answer = request => new TranslationResult("", request.SourceLanguage,
            correctionStatus: TranslationCorrectionStatus.Ambiguous, targetLanguage: request.TargetLanguage);

        var response = await RunPausedAsync(t.World, t.History.AfterSaving, revocation, ControllerOperations.TranslationTranslate, Translate);

        Assert.Equal("not_translated", response.Code);
        Assert.True(response.Changed);
        Assert.Equal(1, await t.SavedAsync());
    }

    private sealed class GatedHistory : ITranslationHistoryStore
    {
        private readonly InMemoryTranslationHistoryStore _inner = new();

        public Gate AfterSaving { get; } = new();

        public Task<IReadOnlyList<TranslationEntry>> LoadAsync(CancellationToken cancellationToken = default) => _inner.LoadAsync(cancellationToken);

        public async Task AddOrUpdateAsync(TranslationEntry entry, CancellationToken cancellationToken = default)
        {
            await _inner.AddOrUpdateAsync(entry, cancellationToken);
            await AfterSaving.PassAsync();
        }

        public void TrimToLimit(int maximumEntries) => _inner.TrimToLimit(maximumEntries);

        public void Clear() => _inner.Clear();

        public void Remove(Guid entryId) => _inner.Remove(entryId);
    }

    private sealed class GatedFrequentWords : IFrequentWordsService
    {
        public Gate Gate { get; } = new();

        public event EventHandler? Changed { add { } remove { } }

        public IReadOnlyList<FrequentWord> Items => [];

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public async Task<bool> RecordSuccessfulTranslationAsync(string sourceText, string primaryTranslation, string sourceLanguage,
            string targetLanguage, DateTimeOffset? usedAt = null, CancellationToken cancellationToken = default)
        {
            await Gate.PassAsync();
            return true;
        }
    }

    private sealed class NoClipboard : IClipboardService
    {
        public void SetText(string text) => throw new InvalidOperationException("Nothing is copied here.");
    }
}
