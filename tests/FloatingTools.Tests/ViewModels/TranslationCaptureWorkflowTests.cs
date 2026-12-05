using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.Services.Operations;

namespace FloatingTools.Tests.ViewModels;

/// <summary>Captured text and automatic translation, result actions and handoffs between tools. No provider calls.</summary>
public sealed class TranslationCaptureWorkflowTests
{
    [Fact]
    public async Task AutomaticTranslationOff_CaptureWaitsInTheComposer()
    {
        var context = await CreateAsync(Captures("Captured words here"));

        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);

        Assert.Equal("Captured words here", context.ViewModel.InputText);
        Assert.Equal(0, context.Service.CallCount);
        Assert.Empty(context.ViewModel.Items);
    }

    [Fact]
    public async Task AutomaticTranslationOn_CaptureIsTranslatedOnce_KeepingTheOriginal()
    {
        var context = await CreateAsync(Captures("Captured words here"), translateCaptured: true);

        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);

        var request = Assert.Single(context.Service.Requests);
        Assert.Equal(("Captured words here", "en", "he"), (request.Text, request.SourceLanguage, request.TargetLanguage));
        var entry = Assert.Single(context.ViewModel.Items);
        Assert.Equal("Captured words here", entry.SourceText);
        Assert.Equal("[he] Captured words here", entry.MainTranslation);
        Assert.Equal(string.Empty, context.ViewModel.InputText);
    }

    [Fact]
    public async Task TheSameCaptureTwice_AddsOneEntry()
    {
        var context = await CreateAsync(Captures("Same region", "Same region"), translateCaptured: true);

        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);
        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);

        Assert.Equal(1, context.Service.CallCount);
        Assert.Single(context.ViewModel.Items);
        Assert.Equal(string.Empty, context.ViewModel.InputText);
    }

    [Fact]
    public async Task TypedTextIsNeverTreatedAsADuplicateCapture()
    {
        var context = await CreateAsync(Captures("Same words"), translateCaptured: true);
        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);

        context.ViewModel.InputText = "Same words";
        await context.ViewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(2, context.Service.CallCount);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("cancel")]
    [InlineData("fail")]
    public async Task ACaptureWithoutText_SendsNothing(string kind)
    {
        var result = kind switch
        {
            "nothing" => ScreenTextCaptureResult.NoText(),
            "cancel" => ScreenTextCaptureResult.Cancelled(),
            _ => ScreenTextCaptureResult.Failed()
        };
        var context = await CreateAsync(new QueueCapture(result), translateCaptured: true);
        context.ViewModel.InputText = "draft";

        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);

        Assert.Equal(0, context.Service.CallCount);
        Assert.Equal("draft", context.ViewModel.InputText);
    }

    [Fact]
    public async Task ANewCapture_CancelsTheStaleTranslation()
    {
        var context = await CreateAsync(Captures("First region", "Second region"), translateCaptured: true);
        context.Service.Gate = new TaskCompletionSource();

        var first = context.ViewModel.CaptureTextCommand.ExecuteAsync(null);
        await WaitUntil(() => context.Service.CallCount == 1);
        // A second capture while the first translation runs (the command itself is not re-entrant).
        var second = context.ViewModel.TranslateCapturedTextAsync("Second region");
        await WaitUntil(() => context.Service.CallCount == 2);
        context.Service.Gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.True(context.Service.Tokens[0].IsCancellationRequested);
        Assert.Equal("Second region", Assert.Single(context.ViewModel.Items).SourceText);
        Assert.Null(context.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task ChangingLanguages_AppliesToTheNextCapture()
    {
        var context = await CreateAsync(Captures("Hello there"), translateCaptured: true);
        Assert.True(context.Languages.TryUpdate(current => current with { Primary = "de", Secondary = "en" }));

        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);

        Assert.Equal("de", Assert.Single(context.Service.Requests).TargetLanguage);
        Assert.Equal("Type in German or English", context.ViewModel.ComposerPlaceholder);
    }

    [Fact]
    public async Task EntryActions_CopyTheOriginal_AndHandBothTextsOn()
    {
        var context = await CreateAsync(Captures("Original text"), translateCaptured: true);
        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);
        var entry = Assert.Single(context.ViewModel.Items);

        entry.CopySourceCommand.Execute(null);
        await entry.AddToNotesCommand.ExecuteAsync(null);
        await entry.AskInQuickChatCommand.ExecuteAsync(null);

        Assert.True(entry.CanHandOff);
        Assert.Equal("Original text", context.Clipboard.Text);
        Assert.Equal(["Original text\n[he] Original text"], context.Handoff.Notes); // consecutive paragraphs, no empty one

        Assert.Equal(["Original text\n\n[he] Original text"], context.Handoff.QuickChat);
        Assert.Equal(1, context.Service.CallCount); // handing on never translates again
    }

    [Fact]
    public async Task AFailedHandoff_ShowsItsMessage()
    {
        var context = await CreateAsync(Captures("Original text"), translateCaptured: true);
        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);
        context.Handoff.NotesResult = OperationResult<Guid>.Failure(OperationStatus.Unavailable, "Notes cannot be changed right now.");

        await Assert.Single(context.ViewModel.Items).AddToNotesCommand.ExecuteAsync(null);

        Assert.Equal("Notes cannot be changed right now.", context.ViewModel.ErrorMessage);
    }

    [Fact]
    public async Task ComposerText_CanBeHandedOnWithoutTranslating()
    {
        var context = await CreateAsync(Captures());
        Assert.False(context.ViewModel.CanHandOffComposer);

        context.ViewModel.InputText = "A thought to keep";
        Assert.True(context.ViewModel.CanHandOffComposer);
        await context.ViewModel.AddComposerTextToNotesCommand.ExecuteAsync(null);
        await context.ViewModel.AskComposerTextInQuickChatCommand.ExecuteAsync(null);

        Assert.Equal(["A thought to keep"], context.Handoff.Notes);
        Assert.Equal(["A thought to keep"], context.Handoff.QuickChat);
        Assert.Equal(0, context.Service.CallCount);
    }

    [Fact]
    public async Task WithoutOtherTools_HandoffIsHidden()
    {
        var context = await CreateAsync(Captures("Text"), translateCaptured: true, handoff: false);
        await context.ViewModel.CaptureTextCommand.ExecuteAsync(null);
        context.ViewModel.InputText = "draft";

        Assert.False(Assert.Single(context.ViewModel.Items).CanHandOff);
        Assert.False(context.ViewModel.CanHandOffComposer);
    }

    [Fact]
    public async Task ReceivedText_WaitsInTheComposer_WithTheCapturedTextLimit()
    {
        var context = await CreateAsync(Captures());
        var paragraph = string.Join(' ', Enumerable.Repeat("word", 60));

        Assert.Equal(OperationStatus.InvalidInput, context.ViewModel.ReceiveText(" ").Status);
        Assert.True(context.ViewModel.ReceiveText(paragraph).Succeeded);

        Assert.Equal(paragraph, context.ViewModel.InputText);
        Assert.Equal(TranslationInputOrigin.Captured, context.ViewModel.ComposerOrigin);
        Assert.True(context.ViewModel.SendCommand.CanExecute(null));
        Assert.Equal(0, context.Service.CallCount);
    }

    [Fact]
    public async Task Settings_ShareOneLanguageStore_AndNeverHoldTheSameLanguageTwice()
    {
        var context = await CreateAsync(Captures());
        var settings = context.ViewModel.Settings;

        settings.SelectedPrimaryLanguage = "en"; // my second language: the two swap
        Assert.Equal(("en", "he"), (context.Languages.Current.Primary, context.Languages.Current.Secondary));

        settings.SelectedSecondaryLanguage = "fr";
        settings.SelectedTranslationTarget = "de";
        settings.TranslateCapturedText = true;
        settings.TranslateWordsOnHover = false;

        Assert.Equal(new LanguagePreferences("en", "fr", "de", true, false), context.Languages.Current);
        Assert.True(context.ViewModel.TranslateCapturedText);
        Assert.False(context.ViewModel.IsWordHoverTranslationEnabled);
        Assert.Equal("de", context.AppSettings.Languages!.TranslationTarget);
        Assert.StartsWith("Automatic (English ↔ Français)", settings.TranslationTargetChoices[0].DisplayName);

        settings.SelectedTranslationTarget = SettingsViewModel.AutomaticTarget;
        Assert.Null(context.Languages.Current.TranslationTarget);
        Assert.Contains(settings.LanguageChoices, choice => choice is { Value: "he", DisplayName: "עברית (Hebrew)" });
    }

    [Fact]
    public async Task TheLegacyLanguageModeSelector_StillWritesTheSharedTarget()
    {
        var context = await CreateAsync(Captures());

        context.ViewModel.Settings.SelectedLanguageMode = TranslationLanguageMode.EnglishToHebrew;

        Assert.Equal("he", context.Languages.Current.TranslationTarget);
        Assert.Equal(TranslationLanguageMode.EnglishToHebrew, context.AppSettings.LanguageMode);
    }

    // ------------------------------------------------------------------ the Controller's translation

    [Fact]
    public async Task ControllerTranslation_SendsTheComposerOnce_IntoTheLanguageAsked()
    {
        var context = await CreateAsync(Captures());
        context.ViewModel.InputText = "Beautiful";

        var refusal = await context.ViewModel.TranslateComposerAsync("he");

        Assert.Null(refusal);
        var request = Assert.Single(context.Service.Requests);
        Assert.Equal(("Beautiful", "he"), (request.Text, request.TargetLanguage));
        Assert.Equal("[he] Beautiful", context.ViewModel.Items[^1].MainTranslation);
        Assert.Equal(string.Empty, context.ViewModel.InputText);
    }

    [Fact]
    public async Task ControllerTranslation_OfTheSameTextAgain_IsTranslatedAgain()
    {
        var context = await CreateAsync(Captures());

        context.ViewModel.InputText = "Beautiful";
        await context.ViewModel.TranslateComposerAsync("he");
        context.ViewModel.InputText = "Beautiful";
        await context.ViewModel.TranslateComposerAsync("fr");

        Assert.Equal(["he", "fr"], context.Service.Requests.Select(request => request.TargetLanguage));
    }

    [Fact]
    public async Task ControllerTranslation_OfNothing_IsRefused_WithoutARequest()
    {
        var context = await CreateAsync(Captures());
        context.ViewModel.InputText = "   ";

        var refusal = await context.ViewModel.TranslateComposerAsync(null);

        Assert.NotNull(refusal);
        Assert.Empty(context.Service.Requests);
    }

    // ------------------------------------------------------------------ helpers

    private static QueueCapture Captures(params string[] texts) =>
        new([.. texts.Select(ScreenTextCaptureResult.Success)]);

    private static async Task<Context> CreateAsync(
        IScreenTextCaptureService capture,
        bool translateCaptured = false,
        bool handoff = true)
    {
        var service = new RequestRecordingTranslationService();
        var appSettings = new AppSettings();
        var store = new MemorySettingsStore();
        var languages = new LanguagePreferencesService(appSettings, store);
        if (translateCaptured) Assert.True(languages.TryUpdate(current => current with { TranslateCapturedText = true }));
        var savedWords = new SavedWordsService(new InMemorySavedWordsStore());
        await savedWords.InitializeAsync();
        var frequentWords = new FrequentWordsService(new InMemoryFrequentWordsStore());
        await frequentWords.InitializeAsync();
        var clipboard = new RecordingClipboard();
        var handoffs = new RecordingHandoff();
        var viewModel = new TranslationToolViewModel(
            service,
            new InMemoryTranslationHistoryStore(),
            clipboard,
            savedWords,
            new NullSavedWordsExportService(),
            frequentWords,
            appSettings: appSettings,
            settingsStore: store,
            screenTextCaptureService: capture,
            languagePreferences: languages,
            toolHandoff: handoff ? handoffs : null);
        return new Context(viewModel, service, languages, clipboard, handoffs, appSettings);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting.");
            await Task.Delay(5);
        }
    }

    private sealed record Context(
        TranslationToolViewModel ViewModel,
        RequestRecordingTranslationService Service,
        LanguagePreferencesService Languages,
        RecordingClipboard Clipboard,
        RecordingHandoff Handoff,
        AppSettings AppSettings);

    private sealed class QueueCapture(params ScreenTextCaptureResult[] results) : IScreenTextCaptureService
    {
        private readonly Queue<ScreenTextCaptureResult> _results = new(results);

        public Task<ScreenTextCaptureResult> CaptureTextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_results.Count > 0 ? _results.Dequeue() : ScreenTextCaptureResult.Cancelled());
    }

    private sealed class RecordingClipboard : IClipboardService
    {
        public string? Text { get; private set; }

        public void SetText(string text) => Text = text;
    }

    private sealed class MemorySettingsStore : IAppSettingsStore
    {
        public AppSettings Load() => new();

        public bool Save(AppSettings settings) => true;
    }

    internal sealed class RecordingHandoff : IToolHandoff
    {
        public List<string> Notes { get; } = [];

        public List<string> QuickChat { get; } = [];

        public List<string> Translation { get; } = [];

        public OperationResult<Guid> NotesResult { get; set; } = OperationResult<Guid>.Success(Guid.NewGuid());

        public Task<OperationResult<Guid>> AddToNotesAsync(string text, CancellationToken cancellationToken = default)
        {
            Notes.Add(text);
            return Task.FromResult(NotesResult);
        }

        public Task<OperationResult<bool>> PrepareQuickChatDraftAsync(string text, CancellationToken cancellationToken = default)
        {
            QuickChat.Add(text);
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public Task<OperationResult<bool>> OpenInTranslationAsync(string text, CancellationToken cancellationToken = default)
        {
            Translation.Add(text);
            return Task.FromResult(OperationResult<bool>.Success(true));
        }
    }
}

public sealed class ToolHandoffTests
{
    [Fact]
    public async Task ApplicationHandoff_ValidatesOnceForEveryTarget()
    {
        var received = new List<string>();
        var handoff = new ApplicationToolHandoff(
            (text, _) => { received.Add("notes:" + text); return Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid())); },
            text => { received.Add("chat:" + text); return OperationResult<bool>.Success(true); },
            text => { received.Add("translate:" + text); return OperationResult<bool>.Success(true); });
        var tooLong = new string('a', ApplicationToolHandoff.MaximumHandoffLength + 1);

        Assert.Equal(OperationStatus.InvalidInput, (await handoff.AddToNotesAsync(" ")).Status);
        Assert.Equal(OperationStatus.InvalidInput, (await handoff.PrepareQuickChatDraftAsync(tooLong)).Status);
        Assert.Equal(OperationStatus.InvalidInput, (await handoff.OpenInTranslationAsync("")).Status);
        Assert.Empty(received);

        Assert.True((await handoff.AddToNotesAsync("a")).Succeeded);
        Assert.True((await handoff.PrepareQuickChatDraftAsync("b")).Succeeded);
        Assert.True((await handoff.OpenInTranslationAsync("c")).Succeeded);
        Assert.Equal(["notes:a", "chat:b", "translate:c"], received);
    }

    [Fact]
    public async Task WithoutTools_EveryHandoffIsUnavailable()
    {
        var handoff = UnavailableToolHandoff.Instance;

        Assert.Equal(OperationStatus.Unavailable, (await handoff.AddToNotesAsync("a")).Status);
        Assert.Equal(OperationStatus.Unavailable, (await handoff.PrepareQuickChatDraftAsync("a")).Status);
        Assert.Equal(OperationStatus.Unavailable, (await handoff.OpenInTranslationAsync("a")).Status);
    }

    [Fact]
    public async Task Notes_ReceiveANewNote_AndTheOpenNoteIsLeftAsItWas()
    {
        var store = new MemoryNotesStore();
        var notes = new NotesToolViewModel(store, TimeSpan.Zero);
        await notes.InitializeAsync();
        var existing = await notes.AddTextNoteAsync("Existing note");
        Assert.True(existing.Succeeded);

        var added = await notes.AddTextNoteAsync("Price is $5 and $x$ stays text\r\nC:\\Temp\\a.txt\r\n\r\nשורה בעברית");

        Assert.True(added.Succeeded);
        Assert.NotEqual(existing.Value, added.Value);
        Assert.Equal(2, store.State.Notes.Count);
        var first = store.State.Notes.Single(note => note.Id == existing.Value);
        Assert.Equal("Existing note", Assert.IsType<TextNoteBlock>(Assert.Single(first.Blocks)).Text);
        var note = store.State.Notes.Single(candidate => candidate.Id == added.Value);
        var block = Assert.IsType<TextNoteBlock>(Assert.Single(note.Blocks));
        Assert.Contains("C:\\Temp\\a.txt", block.Text);
        Assert.Contains("שורה בעברית", block.Text);
        Assert.Equal("Price is $5 and $x$ stays text\nC:\\Temp\\a.txt\n\nשורה בעברית",
            FloatingTools.App.Notes.MathInput.InlineMathText.Parse(block.Text, escapes: block.MathEscapes)
                .OfType<FloatingTools.App.Notes.MathInput.InlineTextSpan>().Single().Text);
    }

    [Fact]
    public async Task Notes_RefuseEmptyText()
    {
        var store = new MemoryNotesStore();
        var notes = new NotesToolViewModel(store, TimeSpan.Zero);
        await notes.InitializeAsync();

        Assert.Equal(OperationStatus.InvalidInput, (await notes.AddTextNoteAsync("  \n ")).Status);
        Assert.Empty(store.State.Notes.Where(note => note.Blocks.Count > 0));
    }

    private sealed class MemoryNotesStore : INotesStore
    {
        public NotesStorageState State { get; private set; } = new();

        public Task<NotesStorageState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new NotesStorageState());

        public Task SaveAsync(NotesStorageState state, CancellationToken cancellationToken = default)
        {
            State = new NotesStorageState
            {
                LastOpenedNoteId = state.LastOpenedNoteId,
                Notes = [.. state.Notes]
            };
            return Task.CompletedTask;
        }
    }
}
