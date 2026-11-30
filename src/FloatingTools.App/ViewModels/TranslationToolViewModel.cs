using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Diagnostics;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.OpenAI;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.ViewModels;

internal readonly record struct CaptureTextOutcome(
    bool Started,
    bool SelectionCompleted,
    ScreenTextCaptureStatus? Status,
    string? AppliedText);
public sealed record ContextualWordTranslationRequest(string Word, string Context);

public partial class TranslationToolViewModel : ObservableObject
{
    private readonly ITranslationService _translationService;
    private readonly ITranslationHistoryStore _historyStore;
    private readonly IClipboardService _clipboardService;
    private readonly ISavedWordsService _savedWordsService;
    private readonly IFrequentWordsService _frequentWordsService;
    private readonly IScreenTextCaptureService _screenTextCaptureService;
    private readonly AppSettings _appSettings;
    private readonly IToolHandoff _toolHandoff;
    private TranslationInputOrigin _composerOrigin = TranslationInputOrigin.Typed;
    private bool _historyLoaded;
    private CancellationTokenSource? _translationCancellation;
    private long _latestTranslationRequestId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputFlowDirection))]
    [NotifyPropertyChangedFor(nameof(InputTextAlignment))]
    [NotifyCanExecuteChangedFor(nameof(ClearInputCommand))]
    private string _inputText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TranslateEnglishWordInContextCommand))]
    private bool _isTranslating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearInputCommand))]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _inputValidationMessage;

    [ObservableProperty]
    private string? _captureMessage;

    [ObservableProperty]
    private bool _isCapturingText;

    [ObservableProperty]
    private bool _isAppMenuOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFeedPage))]
    [NotifyPropertyChangedFor(nameof(IsSavedWordsPage))]
    [NotifyPropertyChangedFor(nameof(IsFrequentWordsPage))]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage))]
    private TranslationAssistantPage _currentPage;

    [ObservableProperty]
    private TranslationEntryViewModel? _activeExpandedEntry;

    public TranslationToolViewModel(
        ITranslationService translationService,
        ITranslationHistoryStore historyStore,
        IClipboardService clipboardService,
        IOpenAiConfigurationProvider configurationProvider)
        : this(
            translationService,
            historyStore,
            clipboardService,
            CreateInMemorySavedWordsService(),
            new NullSavedWordsExportService(),
            CreateInMemoryFrequentWordsService(),
            configurationProvider)
    {
    }

    public TranslationToolViewModel(
        ITranslationService translationService,
        ITranslationHistoryStore historyStore,
        IClipboardService clipboardService,
        ISavedWordsService savedWordsService,
        ISavedWordsExportService savedWordsExportService,
        IOpenAiConfigurationProvider configurationProvider)
        : this(
            translationService,
            historyStore,
            clipboardService,
            savedWordsService,
            savedWordsExportService,
            CreateInMemoryFrequentWordsService(),
            configurationProvider)
    {
    }

    public TranslationToolViewModel(
        ITranslationService translationService,
        ITranslationHistoryStore historyStore,
        IClipboardService clipboardService,
        ISavedWordsService savedWordsService,
        ISavedWordsExportService savedWordsExportService,
        IFrequentWordsService frequentWordsService,
        IOpenAiConfigurationProvider configurationProvider,
        AppSettings? appSettings = null,
        IAppSettingsStore? settingsStore = null,
        ISecureApiKeyStore? secureApiKeyStore = null,
        IOpenAiConnectionTester? connectionTester = null,
        IScreenTextCaptureService? screenTextCaptureService = null,
        ISecureApiKeyStore? translationCredentialStore = null,
        IOpenAiConfigurationProvider? applicationConfigurationProvider = null,
        IOpenAiConnectionTester? applicationConnectionTester = null,
        LanguagePreferencesService? languagePreferences = null,
        IToolHandoff? toolHandoff = null)
    {
        _translationService = translationService
            ?? throw new ArgumentNullException(nameof(translationService));
        _historyStore = historyStore
            ?? throw new ArgumentNullException(nameof(historyStore));
        _clipboardService = clipboardService
            ?? throw new ArgumentNullException(nameof(clipboardService));
        _savedWordsService = savedWordsService
            ?? throw new ArgumentNullException(nameof(savedWordsService));
        _frequentWordsService = frequentWordsService
            ?? throw new ArgumentNullException(nameof(frequentWordsService));
        _screenTextCaptureService = screenTextCaptureService
            ?? new UnavailableScreenTextCaptureService();
        _appSettings = appSettings ?? new AppSettings();
        settingsStore ??= new InMemoryAppSettingsStore(_appSettings);
        Languages = languagePreferences ?? new LanguagePreferencesService(_appSettings, settingsStore);
        Translation = new TranslationOperations(_translationService, Languages);
        ScreenText = new ScreenTextOperations(_screenTextCaptureService);
        HoverTranslation = new WordHoverTranslationService(Translation);
        _toolHandoff = toolHandoff ?? UnavailableToolHandoff.Instance;
        Languages.Changed += (_, preferences) =>
        {
            OnPropertyChanged(nameof(TranslateCapturedText));
            OnPropertyChanged(nameof(IsWordHoverTranslationEnabled));
            OnPropertyChanged(nameof(WordLookupScript));
            OnPropertyChanged(nameof(ComposerPlaceholder));
        };
        secureApiKeyStore ??= new InMemorySecureApiKeyStore();
        ArgumentNullException.ThrowIfNull(configurationProvider);
        connectionTester ??= new NullOpenAiConnectionTester();
        SavedWords = new SavedWordsViewModel(
            _savedWordsService,
            _clipboardService,
            savedWordsExportService
                ?? throw new ArgumentNullException(nameof(savedWordsExportService)));
        FrequentWords = new FrequentWordsViewModel(
            _frequentWordsService,
            _savedWordsService,
            _clipboardService,
            savedWordsExportService);

        SendCommand = new AsyncRelayCommand(
            RequestTranslationAsync,
            CanSend,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        CaptureTextCommand = new AsyncRelayCommand(CaptureTextAsync);
        ClearHistoryCommand = new RelayCommand(ClearHistory, CanClearHistory);
        Settings = new SettingsViewModel(
            _appSettings,
            settingsStore,
            secureApiKeyStore,
            configurationProvider,
            connectionTester,
            ApplyHistoryLimit,
            translationCredentialStore,
            applicationConfigurationProvider,
            applicationConnectionTester,
            Languages);
        Items.CollectionChanged += (_, _) =>
            ClearHistoryCommand.NotifyCanExecuteChanged();
    }

    public ObservableCollection<TranslationEntryViewModel> Items { get; } = [];

    public SavedWordsViewModel SavedWords { get; }

    public FrequentWordsViewModel FrequentWords { get; }

    public SettingsViewModel Settings { get; }

    public bool IsFeedPage => CurrentPage == TranslationAssistantPage.Feed;

    public bool IsSavedWordsPage =>
        CurrentPage == TranslationAssistantPage.SavedWords;

    public bool IsFrequentWordsPage =>
        CurrentPage == TranslationAssistantPage.FrequentWords;

    public bool IsSettingsPage => CurrentPage == TranslationAssistantPage.Settings;

    public IAsyncRelayCommand SendCommand { get; }

    public IAsyncRelayCommand CaptureTextCommand { get; }

    public IRelayCommand ClearHistoryCommand { get; }

    public event EventHandler? ComposerFocusRequested;
    public event EventHandler? UndoableComposerChangeRequested;
    public event EventHandler? UserResultAdded;

    /// <summary>
    /// Outcome of the most recent capture for existing status consumers.
    /// Global shortcuts use CaptureTextOutcome for their own invocation.
    /// </summary>
    public ScreenTextCaptureStatus? LastCaptureStatus { get; private set; }

    public bool LastCaptureProducedText { get; private set; }

    /// <summary>The shared language preferences (also read by Notes AI and the settings pages).</summary>
    public LanguagePreferencesService Languages { get; }

    /// <summary>Translation as application operations (the same ones a controller would call).</summary>
    public TranslationOperations Translation { get; }

    /// <summary>Screen text capture as an application operation.</summary>
    public ScreenTextOperations ScreenText { get; }

    /// <summary>Word meanings for the hover popup (cached, deduplicated).</summary>
    public WordHoverTranslationService HoverTranslation { get; }

    /// <summary>Captured text is translated right away (the user turned it on in Translation settings).</summary>
    public bool TranslateCapturedText => Languages.Current.TranslateCapturedText;

    public bool IsWordHoverTranslationEnabled => Languages.Current.TranslateWordsOnHover;

    /// <summary>The words hover and double-click offer: those of my second language (English for a Hebrew speaker).</summary>
    public WritingScript WordLookupScript => Languages.Current.LookupScript;

    /// <summary>Where the composer's text came from: captured text may be a few paragraphs long.</summary>
    internal TranslationInputOrigin ComposerOrigin => _composerOrigin;

    private async Task CaptureTextAsync()
    {
        var outcome = await CaptureTextForShortcutAsync();
        if (outcome.AppliedText is { } text && TranslateCapturedText)
            await TranslateCapturedTextAsync(text);
    }

    /// <summary>
    /// Sends captured text for translation (Ctrl+Alt+T, or any capture with automatic
    /// translation on). The text is in the composer first, so a failure leaves it there.
    /// </summary>
    internal async Task TranslateCapturedTextAsync(string capturedText)
    {
        if (!string.Equals(InputText, capturedText, StringComparison.Ordinal))
        {
            InputText = capturedText;
        }

        _composerOrigin = TranslationInputOrigin.Captured;
        RefreshComposerValidation();
        if (SendCommand.CanExecute(null))
        {
            await SendCommand.ExecuteAsync(null);
        }
    }

    internal async Task<CaptureTextOutcome> CaptureTextForShortcutAsync()
    {
        if (IsCapturingText)
        {
            return default;
        }

        LastCaptureProducedText = false;
        IsCapturingText = true;
        CaptureMessage = "Reading text…";
        ErrorMessage = null;
        LastCaptureStatus = null;
        try
        {
            var capture = await ScreenText.CaptureTextAsync();
            CaptureMessage = null;
            var status = capture.Status switch
            {
                OperationStatus.Succeeded => ScreenTextCaptureStatus.Success,
                OperationStatus.NothingFound => ScreenTextCaptureStatus.NoText,
                OperationStatus.Cancelled => ScreenTextCaptureStatus.Cancelled,
                _ => ScreenTextCaptureStatus.Failed
            };
            LastCaptureStatus = status;
            string? appliedText = null;
            switch (capture.Status)
            {
                case OperationStatus.Succeeded:
                    UndoableComposerChangeRequested?.Invoke(this, EventArgs.Empty);
                    InputText = capture.Value!.Text;
                    _composerOrigin = TranslationInputOrigin.Captured;
                    RefreshComposerValidation();
                    appliedText = capture.Value.Text;
                    LastCaptureProducedText = true;
                    ComposerFocusRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case OperationStatus.NothingFound:
                    CaptureMessage = capture.Message;
                    break;
                case OperationStatus.Cancelled:
                    break;
                default:
                    ErrorMessage = capture.Message;
                    break;
            }

            return new CaptureTextOutcome(
                Started: true,
                capture.Value?.SelectionCompleted ?? false,
                status,
                appliedText);
        }
        catch
        {
            LastCaptureProducedText = false;
            CaptureMessage = null;
            LastCaptureStatus = ScreenTextCaptureStatus.Failed;
            ErrorMessage = ScreenTextOperations.FailedMessage;
            return new CaptureTextOutcome(true, false, ScreenTextCaptureStatus.Failed, null);
        }
        finally
        {
            IsCapturingText = false;
        }
    }

    public FlowDirection InputFlowDirection =>
        TextDirectionResolver.Resolve(InputText).ToFlowDirection();

    public TextAlignment InputTextAlignment =>
        TextDirectionResolver.Resolve(InputText).ToPhysicalTextAlignment();

    public async Task LoadHistoryAsync(CancellationToken cancellationToken = default)
    {
        if (_historyLoaded)
        {
            return;
        }

        var entries = await _historyStore.LoadAsync(cancellationToken);
        foreach (var entry in entries
                     .OrderBy(entry => entry.CreatedAt)
                     .TakeLast(_appSettings.HistoryLimit))
        {
            Items.Add(CreateEntryViewModel(entry));
        }

        ApplyHistoryLimit(_appSettings.HistoryLimit);

        _historyLoaded = true;
    }

    /// <summary>A capture of the same text a moment after the previous one adds no second entry.</summary>
    internal static readonly TimeSpan DuplicateCaptureWindow = TimeSpan.FromSeconds(15);

    public async Task RequestTranslationAsync()
    {
        if (!CanSend())
        {
            return;
        }

        var sourceText = InputText;
        var origin = _composerOrigin;
        if (origin == TranslationInputOrigin.Captured && IsRepeatOfLatestEntry(sourceText))
        {
            // The same region read twice (a double shortcut press): the entry is already there.
            InputText = string.Empty;
            UserResultAdded?.Invoke(this, EventArgs.Empty);
            ComposerFocusRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        await ExecuteTranslationAsync(
            sourceText,
            clearComposerOnSuccess: true,
            origin == TranslationInputOrigin.Captured ? "captured_ui_pipeline" : "ui_pipeline",
            cancellationToken => Translation.TranslateTextAsync(
                sourceText,
                origin,
                cancellationToken: cancellationToken));
    }

    private bool IsRepeatOfLatestEntry(string sourceText) =>
        Items.Count > 0
        && Items[^1] is { } latest
        && string.Equals(latest.SourceText.Trim(), sourceText.Trim(), StringComparison.Ordinal)
        && DateTimeOffset.UtcNow - latest.Entry.CreatedAt < DuplicateCaptureWindow;

    [RelayCommand(
        CanExecute = nameof(CanTranslateEnglishWordInContext),
        AllowConcurrentExecutions = false)]
    private async Task TranslateEnglishWordInContextAsync(
        ContextualWordTranslationRequest? request)
    {
        if (!CanTranslateEnglishWordInContext(request))
        {
            return;
        }

        await ExecuteTranslationAsync(
            request!.Word,
            clearComposerOnSuccess: false,
            "contextual_word_ui_pipeline",
            cancellationToken => Translation.TranslateWordAsync(
                request.Word,
                request.Context,
                cancellationToken));
    }

    private bool CanTranslateEnglishWordInContext(ContextualWordTranslationRequest? request) =>
        !IsTranslating
        && request is { Word.Length: > 0, Context.Length: > 0 };

    private async Task ExecuteTranslationAsync(
        string sourceText,
        bool clearComposerOnSuccess,
        string timingOperation,
        Func<CancellationToken, Task<OperationResult<TextTranslation>>> translateAsync)
    {
        using var timing = DebugAiRequestTiming.Start("translation", timingOperation);
        var requestId = Interlocked.Increment(ref _latestTranslationRequestId);
        var requestCancellation = new CancellationTokenSource();
        var previousCancellation = Interlocked.Exchange(
            ref _translationCancellation,
            requestCancellation);
        previousCancellation?.Cancel();

        IsTranslating = true;
        ErrorMessage = null;
        timing.Mark("local_state_prepared");

        try
        {
            timing.Mark("service_request_started");
            var operation = await translateAsync(requestCancellation.Token);
            timing.Mark("service_result_available");
            if (requestId != Volatile.Read(ref _latestTranslationRequestId))
            {
                timing.Complete("superseded");
                return;
            }

            if (!operation.Succeeded)
            {
                // A stale or cancelled request never shows its failure; the current one does.
                if (operation.Status != OperationStatus.Cancelled)
                    ErrorMessage = operation.Message;
                timing.Complete(operation.Status.ToString());
                return;
            }

            var translation = operation.Value!;
            var result = translation.Result;
            var direction = translation.Route.ToDirection();

            var now = DateTimeOffset.UtcNow;
            var entry = new TranslationEntry
            {
                Id = Guid.NewGuid(),
                SourceText = sourceText,
                Result = result,
                CreatedAt = now,
                IsFavorite = false,
                UsageCount = 1,
                LastUsedAt = now
            };

            await _historyStore.AddOrUpdateAsync(entry, requestCancellation.Token);
            timing.Mark("history_persisted");
            if (requestId != Volatile.Read(ref _latestTranslationRequestId))
            {
                timing.Complete("superseded");
                return;
            }

            Items.Add(CreateEntryViewModel(entry));
            ApplyHistoryLimit(_appSettings.HistoryLimit);
            UserResultAdded?.Invoke(this, EventArgs.Empty);
            if (clearComposerOnSuccess)
            {
                InputText = string.Empty;
                ComposerFocusRequested?.Invoke(this, EventArgs.Empty);
            }
            timing.Mark("ui_updated");

            if (result.CorrectionStatus != TranslationCorrectionStatus.Ambiguous
                && !string.IsNullOrWhiteSpace(result.MainTranslation))
            {
                try
                {
                    await _frequentWordsService.RecordSuccessfulTranslationAsync(
                        sourceText,
                        result.MainTranslation,
                        result.DetectedLanguage ?? direction.SourceLanguage,
                        result.TargetLanguage ?? direction.TargetLanguage,
                        now,
                        CancellationToken.None);
                    timing.Mark("frequency_data_persisted");
                }
                catch (Exception)
                {
                    // Frequency tracking is secondary and must never hide a
                    // successful translation from the user.
                }
            }

            timing.Complete("success");
        }
        catch (OperationCanceledException)
            when (requestCancellation.IsCancellationRequested)
        {
            timing.Complete("cancelled");
        }
        catch (Exception)
            when (requestId != Volatile.Read(ref _latestTranslationRequestId))
        {
            timing.Complete("superseded");
        }
        catch (TranslationProviderNotConfiguredException exception)
            when (requestId == Volatile.Read(ref _latestTranslationRequestId))
        {
            ErrorMessage = exception.Message;
            timing.Complete("not_configured");
        }
        catch (TranslationServiceException exception)
            when (requestId == Volatile.Read(ref _latestTranslationRequestId))
        {
            ErrorMessage = exception.Message;
            timing.Complete("service_failure");
        }
        catch (Exception)
            when (requestId == Volatile.Read(ref _latestTranslationRequestId))
        {
            ErrorMessage = "Translation failed. Please try again.";
            timing.Complete("failure");
        }
        finally
        {
            if (requestId == Volatile.Read(ref _latestTranslationRequestId))
            {
                Interlocked.CompareExchange(
                    ref _translationCancellation,
                    null,
                    requestCancellation);
                IsTranslating = false;
            }

            requestCancellation.Dispose();
        }
    }
    [RelayCommand(CanExecute = nameof(CanClearInput))]
    private void ClearInput()
    {
        UndoableComposerChangeRequested?.Invoke(this, EventArgs.Empty);
        InputText = string.Empty;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void ToggleAppMenu()
    {
        IsAppMenuOpen = !IsAppMenuOpen;
    }

    [RelayCommand]
    private void OpenFeed() => NavigateToPage(TranslationAssistantPage.Feed);

    [RelayCommand]
    private void OpenSavedWords()
        => NavigateToPage(TranslationAssistantPage.SavedWords);

    [RelayCommand]
    private void OpenFrequentWords()
        => NavigateToPage(TranslationAssistantPage.FrequentWords);

    [RelayCommand]
    private void OpenSettings()
        => NavigateToPage(TranslationAssistantPage.Settings);

    [RelayCommand]
    private void BackToFeed()
        => NavigateToPage(TranslationAssistantPage.Feed);

    private void NavigateToPage(TranslationAssistantPage destination)
    {
        CloseAppMenu();
        if (CurrentPage == destination)
        {
            return;
        }

        if (CurrentPage == TranslationAssistantPage.Settings)
        {
            Settings.CancelApiKeyEditCommand.Execute(null);
        }

        CurrentPage = destination;
    }

    private void CloseAppMenu() => IsAppMenuOpen = false;

    private bool CanSend() =>
        TranslationOperations.Validate(InputText, _composerOrigin) is null;

    private bool CanClearInput() =>
        !string.IsNullOrEmpty(InputText) || !string.IsNullOrEmpty(ErrorMessage);

    private void ClearHistory()
    {
        try
        {
            _historyStore.Clear();
            foreach (var entry in Items) entry.Detach();
            ActiveExpandedEntry = null;
            Items.Clear();
        }
        catch
        {
            ErrorMessage = "Could not clear history.";
        }
        finally
        {
            CloseAppMenu();
        }
    }

    private bool CanClearHistory() => Items.Count > 0;

    [RelayCommand]
    private void DeleteEntry(TranslationEntryViewModel? entry)
    {
        if (entry is null || !Items.Contains(entry)) return;
        try
        {
            _historyStore.Remove(entry.Entry.Id);
            entry.Detach();
            if (ReferenceEquals(ActiveExpandedEntry, entry)) ActiveExpandedEntry = null;
            Items.Remove(entry);
        }
        catch
        {
            ErrorMessage = "Could not delete this translation.";
        }
    }

    private void ApplyHistoryLimit(int maximumEntries)
    {
        maximumEntries = HistoryLimitOptions.Normalize(maximumEntries);
        while (Items.Count > maximumEntries)
        {
            var oldest = Items[0];
            oldest.Detach();
            if (ReferenceEquals(ActiveExpandedEntry, oldest)) ActiveExpandedEntry = null;
            Items.RemoveAt(0);
        }

        try
        {
            _historyStore.TrimToLimit(maximumEntries);
        }
        catch
        {
            ErrorMessage = "Could not update history.";
        }
    }

    private TranslationEntryViewModel CreateEntryViewModel(TranslationEntry entry) =>
        new(
            entry,
            _clipboardService,
            _historyStore,
            errorMessage => ErrorMessage = errorMessage,
            ToggleEntryActions,
            _translationService,
            _savedWordsService,
            _toolHandoff);

    private void ToggleEntryActions(TranslationEntryViewModel entry)
    {
        if (entry.IsExpanded)
        {
            entry.SetExpanded(false);
            if (ReferenceEquals(ActiveExpandedEntry, entry))
            {
                ActiveExpandedEntry = null;
            }

            return;
        }

        ActiveExpandedEntry?.SetExpanded(false);
        entry.SetExpanded(true);
        ActiveExpandedEntry = entry;
    }

#if DEBUG
    internal void AddDebugPreviewEntry(TranslationEntry entry)
    {
        Items.Add(new TranslationEntryViewModel(
            entry,
            _clipboardService,
            new InMemoryTranslationHistoryStore(),
            errorMessage => ErrorMessage = errorMessage,
            ToggleEntryActions,
            _translationService,
            _savedWordsService));
    }
#endif

    partial void OnInputTextChanged(string value)
    {
        CaptureMessage = null;
        // An emptied composer starts over as typed text (the typed-text limit applies again).
        if (string.IsNullOrWhiteSpace(value)) _composerOrigin = TranslationInputOrigin.Typed;
        RefreshComposerValidation();
        OnPropertyChanged(nameof(CanHandOffComposer));
    }

    private void RefreshComposerValidation()
    {
        InputValidationMessage = string.IsNullOrWhiteSpace(InputText)
            ? null
            : TranslationOperations.Validate(InputText, _composerOrigin);
        SendCommand.NotifyCanExecuteChanged();
    }

    private static ISavedWordsService CreateInMemorySavedWordsService()
    {
        var service = new SavedWordsService(new InMemorySavedWordsStore());
        service.InitializeAsync().GetAwaiter().GetResult();
        return service;
    }

    private static IFrequentWordsService CreateInMemoryFrequentWordsService()
    {
        var service = new FrequentWordsService(new InMemoryFrequentWordsStore());
        service.InitializeAsync().GetAwaiter().GetResult();
        return service;
    }

}
