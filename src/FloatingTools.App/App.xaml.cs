using System.IO;
using System.Net.Http;
using System.Windows;
#if DEBUG
using FloatingTools.App.Debugging;
#endif
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Ai.Spending;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Languages;
using FloatingTools.App.Services.Operations;
using FloatingTools.App.Services.History;
using FloatingTools.App.Services.Navigation;
using FloatingTools.App.Services.Shortcuts;
using FloatingTools.App.Services.Pdf.Pdfium;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.App;

public partial class App : Application
{
    private AiClient? _aiClient;
    private AiSpendingWatcher? _aiSpendingWatcher;
    private ILocalOcrService? _localOcrService;
    private PdfiumEngine? _pdfEngine;
    private JsonNotesReaderStateStore? _notesReaderState;
    private SingleInstanceGuard? _instance;
    private ControllerHost? _controllerHost;

    /// <summary>
    /// The application operations the GUI uses, gathered in one place; the Controller endpoint
    /// (docs/controller.md) calls them when AI Menu control is on. Null until startup has built the tools.
    /// </summary>
    internal ApplicationOperations? Operations { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One FloatingTools per user and data folder: a second launch shows the running one and
        // exits before it reads or writes anything.
        _instance = SingleInstanceGuard.Acquire(AppDataLocation.IsolationScope);
        if (!_instance.IsFirstInstance)
        {
            _instance.SignalFirstInstance();
            _instance.Dispose();
            _instance = null;
            Shutdown();
            return;
        }

        var settingsPath = AppDataLocation.PathOf("settings.json");
        var settingsService = new SettingsService(settingsPath);
        var settings = settingsService.Load();
        // N7: the Notes formatting defaults are live from the first frame (Notes views bind to them).
        FloatingTools.App.Notes.Formatting.NotesTextDefaults.Shared.Apply(settings.Notes.ToDefaults());
        // The user's languages, shared by Translation, captured text, word hover and Notes AI.
        var languagePreferences = new LanguagePreferencesService(settings, settingsService);

        var appAppearanceResolver = new AppAppearanceResolver(
            () => new WindowsThemeReader().ReadCurrentTheme());
        // ThemeService appends its own managed Colors.Dark/Light.xaml
        // dictionary after App.xaml's permanent Colors.Dark.xaml baseline
        // (see App.xaml) — being last in merge order, it's what
        // DynamicResource-bound content actually resolves against.
        var themeService = new ThemeService(
            settings.Appearance,
            appAppearanceResolver,
            new WindowsThemeWatcher(),
            Resources,
            settings.AppearanceStyle);
        var credentialDirectory = AppDataLocation.Root;
        // The shared AI platform: one DPAPI key per provider, routing from settings, one client.
        var aiCredentials = new AiCredentialVault(credentialDirectory);
        // Earlier versions could keep a Translation or Quick Chat key of their own; when the
        // application has no OpenAI key yet, that key becomes it (the old files stay untouched).
        aiCredentials.PromoteLegacyOpenAiKey(
            new WindowsDpapiApiKeyStore(Path.Combine(credentialDirectory, AiCredentialVault.LegacyTranslationFileName)),
            new WindowsDpapiApiKeyStore(Path.Combine(credentialDirectory, AiCredentialVault.LegacyQuickChatFileName)));
        var aiRouting = new AiRouting(settings);
        var aiModels = new AiModelCatalog(Path.Combine(credentialDirectory, "ai-models.json"));
        // The shared AI spending ledger (FloatingTools and AI Menu both count in it) and the
        // provider privacy rule: every billable request passes both before anything is sent.
        var aiSpending = AiSpendingLedger.Open(AiSpendingFiles.DefaultRoot());
        var aiPrivacy = new AiProviderPrivacy(settings.Ai);
        _aiClient = AiClient.Create(aiRouting, aiCredentials, aiModels, aiSpending, aiPrivacy);
        var aiClient = _aiClient;
        // The emergency stop can be pressed in either app: running requests here stop as soon as
        // the folder event or the one-second check sees it (also after a quick Stop and Resume).
        _aiSpendingWatcher = new AiSpendingWatcher(aiSpending.Root!, aiSpending.ReadStopState);
        _aiSpendingWatcher.StopRequested += (_, _) => aiClient.StopAll();

        var aiSettings = new AiSettingsViewModel(settings, settingsService, aiRouting, aiClient, new SynchronizationContextUiDispatcher());
        AiRouteChoiceViewModel RouteChoice(AiPurpose purpose) => aiSettings.RouteFor(purpose);
        ITranslationService translationService = new AiTranslationService(aiClient);
        var placementService = new WindowPlacementService(
            settings, new ApplicationLanguageResolver());
        if (settings.WindowPlacement is { } savedPlacement)
            settings.WindowPlacement = savedPlacement with
            {
                TopOpeningDirection = placementService.ResolveTopOpeningDirection()
            };
        _localOcrService = new RapidOcrLocalOcrService(
            Path.Combine(AppContext.BaseDirectory, "models", "v5"));
        var screenTextCaptureService = new ScreenTextCaptureService(
            placementService,
            new WindowsScreenRegionCaptureService(),
            _localOcrService);
        var translationHistoryStore = new JsonTranslationHistoryStore(AppDataLocation.PathOf("translation-history.json"));
        var savedWordsPath = AppDataLocation.PathOf("saved-words.json");
        var savedWordsService = new SavedWordsService(
            new JsonSavedWordsStore(savedWordsPath));
        await savedWordsService.InitializeAsync();
        var frequentWordsPath = AppDataLocation.PathOf("frequent-words.json");
        var frequentWordsService = new FrequentWordsService(
            new JsonFrequentWordsStore(frequentWordsPath));
        await frequentWordsService.InitializeAsync();
        var notesPath = AppDataLocation.PathOf("notes.json");
        // The user's own names for math words, read when formulas are typed (created on first use).
        MathAliasFile.Configure(AppDataLocation.PathOf(MathAliasFile.FileName));
        var notesAssetsPath = AppDataLocation.PathOf("notes-assets");
        // N9: one Notes asset store for every file a note owns (images, captures, documents).
        var notesAssets = new NotesAssetStore(notesAssetsPath);
        // Notes AI: the assistant of selected text. Its actions use the Notes editing, Formula and
        // Other routes (Settings → AI), and long answers are handed to Quick Chat.
        Func<string, string, string, Task<bool>>? openInQuickChat = null;
        var applicationLanguageResolver = new ApplicationLanguageResolver();
        var notesAi = new NoteAiAssistant(
            new AiNoteService(aiClient),
            openInQuickChat: (question, selectedText, answer) =>
                openInQuickChat?.Invoke(question, selectedText, answer) ?? Task.FromResult(false),
            language: applicationLanguageResolver.Resolve(settings.ApplicationLanguage),
            languages: () => languagePreferences.Current);
        var notesToolViewModel = new NotesToolViewModel(
            new JsonNotesStore(notesPath),
            imageStore: new LocalNotesImageStore(notesAssets),
            documentStore: new LocalNotesDocumentStore(notesAssets),
            documentService: new WindowsNoteDocumentService(),
            // N10–N13: the internal PDF reader. Nothing native starts until a document is read.
            pdfEngine: _pdfEngine = new PdfiumEngine(),
            readerState: _notesReaderState = new JsonNotesReaderStateStore(AppDataLocation.PathOf("notes-reader-state.json")),
            clipboardService: new WindowsClipboardService(),
            linkLauncher: new WindowsNoteLinkLauncher(),
            exportService: new WindowsNoteExportService(),
            importService: new WindowsNoteImportService(),
            screenImageCaptureService: screenTextCaptureService,
            // N7: the Notes settings live in the Notes overview, saved with the other settings.
            defaults: new NotesDefaultsViewModel(settings, settingsService),
            ai: notesAi);
        await notesToolViewModel.InitializeAsync();
        var quickChatImageStore = new LocalQuickChatImageStore();
        var quickChatAttachmentContentCache = new QuickChatAttachmentContentCache();
        var activeQuickChatConversation = new ActiveQuickChatConversation(
            new JsonQuickChatLibrary(),
            new QuickChatAiService(
                aiClient,
                new QuickChatRequestBuilder(
                    quickChatImageStore,
                    quickChatAttachmentContentCache)),
            quickChatImageStore,
            attachmentContentCache: quickChatAttachmentContentCache);
        var quickChatSettingsViewModel = new QuickChatSettingsViewModel(RouteChoice(AiPurpose.QuickChat));
        // Text from one tool to another: a new note, a Quick Chat draft, the Translation composer.
        FloatingToolbarViewModel? toolbarForHandoff = null;
        TranslationToolViewModel? translationForHandoff = null;
        QuickChatViewModel? quickChatForHandoff = null;
        var toolHandoff = new ApplicationToolHandoff(
            addToNotes: async (text, cancellationToken) =>
            {
                var added = await notesToolViewModel.AddTextNoteAsync(text, cancellationToken);
                if (added.Succeeded) toolbarForHandoff?.SelectToolCommand.Execute(ToolId.Notes);
                return added;
            },
            prepareQuickChatDraft: text =>
            {
                if (quickChatForHandoff is not { } quickChat)
                    return OperationResult<bool>.Failure(OperationStatus.Unavailable, "Quick Chat is not available.");
                // A draft only: an unsent draft is kept and the text added below it; nothing is sent.
                quickChat.DraftText = string.IsNullOrWhiteSpace(quickChat.DraftText)
                    ? text
                    : quickChat.DraftText.TrimEnd() + "\n\n" + text;
                quickChat.BackToChatCommand.Execute(null);
                toolbarForHandoff?.SelectToolCommand.Execute(ToolId.QuickChat);
                return OperationResult<bool>.Success(true);
            },
            openInTranslation: text =>
            {
                var received = translationForHandoff?.ReceiveText(text)
                    ?? OperationResult<bool>.Failure(OperationStatus.Unavailable, "Translation is not available.");
                if (received.Succeeded) toolbarForHandoff?.SelectToolCommand.Execute(ToolId.Translation);
                return received;
            },
            addMarkdownToNotes: async (markdown, cancellationToken) =>
            {
                // A Quick Chat answer as a new note, read by the Markdown importer; nothing existing changes.
                var added = await notesToolViewModel.AddMarkdownNoteAsync(markdown, cancellationToken);
                if (added.Succeeded) toolbarForHandoff?.SelectToolCommand.Execute(ToolId.Notes);
                return added;
            },
            appendToNote: async (text, kind, noteId, cancellationToken) =>
            {
                // The end of the note the user chose; nothing in it is replaced, one Undo takes it back.
                var added = await notesToolViewModel.AddToNotesAsync(text, kind, noteId, cancellationToken);
                if (added.Succeeded) toolbarForHandoff?.SelectToolCommand.Execute(ToolId.Notes);
                return added;
            },
            lastOpenedNote: () => notesToolViewModel.LastOpenedNoteTarget,
            addToNotesForStep: async (text, kind, noteId, authority) =>
            {
                // The Controller's: Notes asks the step's authority again at the change itself;
                // showing Notes afterwards is one more effect, only while the step may still act.
                var added = await notesToolViewModel.AddToNotesAsync(text, kind, noteId, authority.Token, authority);
                if (added.Succeeded && authority.MayStillAct) toolbarForHandoff?.SelectToolCommand.Execute(ToolId.Notes);
                return added;
            });
        var quickChatViewModel = new QuickChatViewModel(
            activeQuickChatConversation,
            quickChatImageStore,
            new WindowsClipboardService(),
            new WindowsClipboardImageProvider(),
            new SynchronizationContextUiDispatcher(),
            quickChatSettingsViewModel,
            configurationProblem: () => aiClient.CheckReady(aiClient.Resolve(AiPurpose.QuickChat))?.Message,
            toolHandoff: toolHandoff);
        quickChatForHandoff = quickChatViewModel;
        var translationToolViewModel = new TranslationToolViewModel(
            translationService,
            translationHistoryStore,
            new WindowsClipboardService(),
            savedWordsService,
            new WindowsSavedWordsExportService(),
            frequentWordsService,
            settings,
            settingsService,
            screenTextCaptureService,
            languagePreferences,
            toolHandoff,
            aiSettings,
            RouteChoice(AiPurpose.Translation));
        translationForHandoff = translationToolViewModel;
        await translationToolViewModel.LoadHistoryAsync();
#if DEBUG
        DebugTranslationFeedSeeder.Seed(translationToolViewModel);
#endif
        var viewModel = new FloatingToolbarViewModel(
            settings.LastUsedTool,
            settings.ActiveToolPanelSize,
            settings.StandardPanelZoomPercentage
                ?? PanelZoomCalculator.DefaultPercentage,
            settings.LargePanelZoomPercentage
                ?? PanelZoomCalculator.DefaultPercentage,
            ToolOrder.Normalize(settings.ToolOrder));
        toolbarForHandoff = viewModel;
        var calendarToolViewModel = new CalendarToolViewModel(
            settings,
            settingsService,
            new CalendarLanguageResolver(settings),
            new HebrewCalendarHolidayProvider(),
            new JsonCalendarStore(),
            new WindowsClipboardService());
        translationToolViewModel.Settings.ApplicationLanguageChanged +=
            _ => calendarToolViewModel.RefreshApplicationLanguage();
        notesToolViewModel.ApplicationLanguage = applicationLanguageResolver.Resolve(settings.ApplicationLanguage);
        translationToolViewModel.Settings.ApplicationLanguageChanged += mode =>
        {
            notesAi.Language = applicationLanguageResolver.Resolve(mode);
            notesToolViewModel.ApplicationLanguage = notesAi.Language;
        };
        // A long Notes AI answer continues in Quick Chat: the finished exchange joins the
        // conversation (no second request) and the panel shows it.
        openInQuickChat = async (question, selectedText, answer) =>
        {
            await activeQuickChatConversation.InitializeAsync();
            await activeQuickChatConversation.AppendCompletedExchangeAsync(
                NoteAiAssistant.QuickChatQuestion(question, selectedText), answer);
            quickChatViewModel.BackToChatCommand.Execute(null);
            viewModel.SelectToolCommand.Execute(ToolId.QuickChat);
            return true;
        };
        // The floating Quick Chat composer: its window follows the view model; a send or a return shows
        // the conversation in the panel (docs/quick-chat-floating-composer.md).
        _floatingComposer = new QuickChatFloatingComposerPresenter(quickChatViewModel, viewModel);
        translationToolViewModel.Settings.AppearanceChanged +=
            themeService.ApplyAppearance;
        translationToolViewModel.Settings.AppearanceStyleChanged +=
            themeService.ApplyStyle;
        await calendarToolViewModel.InitializeAsync();
        var toolbarWindow = new ToolbarWindow(
            placementService,
            settingsService,
            settings);
        // The Controller tool (docs/controller-assistant.md): a client of AI Menu's assistant. Nothing
        // is contacted until the tool is first shown. "Turn on" is the owner's click on this button.
        ControllerSettingsViewModel? controllerSettingsForTool = null;
        // The owner's running instruction and the approvals shown for it (docs/controller-permissions.md).
        var controllerInstruction = new ControllerInstructionScope();
        // The AI Menu program the Controller tool talks to: paired on first use, shown in Settings with Forget.
        var aiMenuPairing = new PairedAiMenuServer(settings, settingsService);
        var controllerApprovals = new ControllerApprovals();
        var controllerToolViewModel = new ControllerToolViewModel(
            AiMenuAssistantPipeClient.ForCurrentUser(controllerInstruction, aiMenuPairing),
            () => settings.Controller.Enabled,
            () => { if (controllerSettingsForTool is not null) controllerSettingsForTool.IsEnabled = true; })
        {
            UiLanguage = applicationLanguageResolver.Resolve(settings.ApplicationLanguage),
            Instruction = controllerInstruction,
            Approvals = controllerApprovals,
            // "Open AI Menu": the paired program only, and only on the owner's click.
            Launcher = new PairedAiMenuLauncher(() => aiMenuPairing.PairedPath),
            Clipboard = new WindowsClipboardService(),
            Handoff = toolHandoff
        };
        translationToolViewModel.Settings.ApplicationLanguageChanged += mode =>
            controllerToolViewModel.UiLanguage = applicationLanguageResolver.Resolve(mode);
        // "Send to…" between the two floating composers; each destination keeps its own send path.
        var composerDestinations = new ComposerDestinations(quickChatViewModel, controllerToolViewModel);
        quickChatViewModel.Destinations = composerDestinations;
        controllerToolViewModel.Destinations = composerDestinations;
        quickChatViewModel.AcceptsImages = () =>
        {
            var route = aiClient.Resolve(AiPurpose.QuickChat);
            return aiClient.Models.CapabilitiesOf(route.Provider, route.Model).SupportsImages;
        };
        _floatingController = new QuickChatFloatingComposerPresenter(controllerToolViewModel, viewModel) { Sibling = _floatingComposer };
        _floatingComposer.Sibling = _floatingController;
        var panelWindow = new PanelWindow(
            viewModel,
            translationToolViewModel,
            notesToolViewModel,
            quickChatViewModel,
            calendarToolViewModel,
            translationToolViewModel.Settings,
            controllerToolViewModel);
        var coordinator = new WindowCoordinator(
            toolbarWindow,
            panelWindow,
            viewModel,
            placementService,
            settingsService,
            settings,
            notesToolViewModel,
            activeQuickChatConversation,
            quickChatViewModel,
            calendarToolViewModel,
            translationToolViewModel,
            new GlobalHotkeyService(),
            themeService,
            screenTextCaptureService);
        translationToolViewModel.Settings.ApplicationLanguageChanged +=
            _ => coordinator.RefreshTopOpeningDirection();
        if (_floatingComposer is not null) _floatingComposer.LauncherProvider = coordinator.GetFloatingComposerLauncher;
        _floatingController.LauncherProvider = coordinator.GetFloatingComposerLauncher;

        // Navigation, shortcuts and the shared item history (see docs/item-history.md).
        var history = new ApplicationHistory();
        notesToolViewModel.History = history;
        quickChatViewModel.History = history;
        translationToolViewModel.History = history;
        calendarToolViewModel.History = history;
        var shortcutRegistry = new ShortcutRegistry(settings.Shortcuts);
        var toolOrderService = new ToolOrderService(viewModel, settings, coordinator.RequestSettingsSave) { History = history };
        coordinator.History = history;
        coordinator.Shortcuts = shortcutRegistry;
        var shortcutRouter = new ApplicationShortcutRouter(shortcutRegistry, viewModel)
        {
            ShowGuide = panelWindow.ShowShortcutGuide,
            DismissGuide = panelWindow.TryDismissShortcutGuide
        };
        toolbarWindow.ShortcutRouter = shortcutRouter;
        panelWindow.AttachNavigation(history, new UndoNoticeModel(history), shortcutRouter);
        translationToolViewModel.Settings.ToolOrder = new ToolOrderSettingsViewModel(toolOrderService);
        translationToolViewModel.Settings.Shortcuts = new ShortcutSettingsViewModel(shortcutRegistry) { ShowGuide = panelWindow.ShowShortcutGuide };
        // Settings follows the app's language (pages, messages, search and the links to it from the
        // tools); each tool keeps its own settings page.
        void ApplySettingsLanguage(ApplicationLanguageMode mode)
        {
            var settingsViewModel = translationToolViewModel.Settings;
            settingsViewModel.ApplyLanguage(applicationLanguageResolver.Resolve(mode));
            translationToolViewModel.SettingsText = settingsViewModel.Text;
            quickChatViewModel.SettingsText = settingsViewModel.Text;
            viewModel.SettingsPanelTitle = settingsViewModel.Text.PanelTitle;
        }

        ApplySettingsLanguage(settings.ApplicationLanguage);
        translationToolViewModel.Settings.ApplicationLanguageChanged += ApplySettingsLanguage;
        // Links under messages (a missing key, a spending limit, pairing, a refused permission) open
        // Settings at the setting that fixes it; they only navigate.
        void OpenSettingsLink(SettingsLink link) => coordinator.OpenSettings(link.Location);
        translationToolViewModel.OpenSettingsLink = OpenSettingsLink;
        quickChatViewModel.OpenSettingsLink = OpenSettingsLink;
        quickChatViewModel.ConfigurationSettingsLink = () =>
            SettingsLinks.For(aiClient.CheckReady(aiClient.Resolve(AiPurpose.QuickChat)));
        controllerToolViewModel.OpenSettingsLink = OpenSettingsLink;
        // Notes AI: a failure Settings can fix (a key, a limit, AI stopped, a provider not used)
        // offers a button to that setting; Notes is saved and left first, as for any Settings link.
        notesAi.SettingsRoute = new NoteAiSettingsRoute(location => coordinator.OpenSettings(location));
        translationToolViewModel.Settings.OpenToolLink = link =>
        {
            var tool = link switch
            {
                SettingsToolLink.NotesSettings or SettingsToolLink.FormulaGuide => ToolId.Notes,
                SettingsToolLink.QuickChatSettings => ToolId.QuickChat,
                SettingsToolLink.CalendarSettings => ToolId.Calendar,
                _ => ToolId.Translation,
            };
            viewModel.SelectToolCommand.Execute(tool);
            switch (link)
            {
                case SettingsToolLink.NotesSettings: notesToolViewModel.OpenSettingsCommand.Execute(null); break;
                case SettingsToolLink.FormulaGuide: notesToolViewModel.ShowFormulaGuide(); break;
                case SettingsToolLink.QuickChatSettings: quickChatViewModel.OpenSettingsCommand.Execute(null); break;
                case SettingsToolLink.CalendarSettings: calendarToolViewModel.OpenSettingsCommand.Execute(null); break;
                default: translationToolViewModel.OpenSettingsCommand.Execute(null); break;
            }
        };
        void ApplyNavigationGestures()
        {
            viewModel.NextToolGesture = shortcutRegistry.DisplayText(ShortcutIds.NextTool);
            viewModel.PreviousToolGesture = shortcutRegistry.DisplayText(ShortcutIds.PreviousTool);
        }

        ApplyNavigationGestures();
        shortcutRegistry.Changed += (_, id) =>
        {
            settings.Shortcuts = shortcutRegistry.ToSettings();
            coordinator.RequestSettingsSave();
            ApplyNavigationGestures();
            // Any change can matter: a key given to an app shortcut also takes it from a global
            // shortcut's default.
            coordinator.RefreshGlobalHotkeys();
        };

        var windowOperations = new WindowOperations(coordinator, viewModel);
        Operations = new ApplicationOperations(
            translationToolViewModel.Translation,
            translationToolViewModel.ScreenText,
            toolHandoff,
            new ApplicationStateReader(
                () => viewModel.ActiveTool,
                () => panelWindow.IsVisible,
                () => translationToolViewModel.IsCapturingText,
                () => translationToolViewModel.IsTranslating,
                languagePreferences,
                _localOcrService as IOcrEngineLifetime))
        {
            QuickChat = new QuickChatOperations(
                activeQuickChatConversation,
                toolHandoff,
                open: () =>
                {
                    quickChatViewModel.BackToChatCommand.Execute(null);
                    viewModel.SelectToolCommand.Execute(ToolId.QuickChat);
                    return OperationResult<bool>.Success(true);
                },
                configurationProblem: () => aiClient.CheckReady(aiClient.Resolve(AiPurpose.QuickChat))?.Message),
            Ai = new AiOperations(aiClient, settings, settingsService, aiRouting),
            Navigation = new NavigationOperations(viewModel, toolOrderService) { Window = windowOperations },
            Window = windowOperations,
            Appearance = new AppearanceOperations(
                translationToolViewModel.Settings,
                () => themeService.CurrentMode,
                () => themeService.CurrentAppliedTheme,
                () => themeService.CurrentStyle),
            // No approver: no operation can delete items on its own (the Controller has no delete operation).
            Items = new ItemOperations(history, notesToolViewModel, quickChatViewModel, translationToolViewModel, calendarToolViewModel)
        };

        // AI Menu control (docs/controller.md): the endpoint exists only while the user has it on.
        // Content disclosure (notes.read, calendar.read) stays unavailable: nothing here can turn it on.
        var controllerPermissions = new ControllerPermissions(settings.Controller, coordinator.RequestSettingsSave);

        var controllerDispatcher = new ControllerDispatcher(
            Operations,
            () => translationToolViewModel.Settings.SelectedApplicationLanguage,
            () => settings.Controller.Enabled,
            typeof(App).Assembly.GetName().Version?.ToString() ?? "0")
        {
            // The tools' own operations, the owner's permissions and the approvals of the Controller tool.
            Workspace = new ApplicationControllerWorkspace(
                viewModel,
                Operations.Navigation!,
                windowOperations,
                notesToolViewModel,
                calendarToolViewModel,
                quickChatViewModel,
                Operations.QuickChat!,
                translationToolViewModel,
                toolHandoff,
                shortcutRegistry,
                Operations.Ai!,
                languagePreferences,
                () => translationToolViewModel.Settings.SelectedApplicationLanguage switch
                {
                    ApplicationLanguageMode.English => ControllerLanguage.English,
                    ApplicationLanguageMode.Hebrew => ControllerLanguage.Hebrew,
                    _ => ControllerLanguage.System
                },
                panelWindow.ShowSettingsSection,
                panelWindow.ShowShortcutGuide,
                () => panelWindow.IsShortcutGuideOpen,
                controllerToolViewModel.Transcript,
                new WindowsClipboardService(),
                () => _floatingComposer?.IsShown == true),
            Permissions = controllerPermissions,
            Approvals = controllerApprovals,
            Instruction = controllerInstruction,
            ClientTrust = aiMenuPairing
        };
        var controllerPipeName = ControllerProtocol.PipeName(AppDataLocation.InstanceHash(AppDataLocation.IsolationScope));
        var uiDispatcher = Dispatcher;
        _controllerHost = new ControllerHost(() => new ControllerPipeServer(
            controllerPipeName,
            (request, peer) => uiDispatcher.InvokeAsync(() => controllerDispatcher.ExecuteAsync(request, peer)).Task.Unwrap()));
        var controllerSettings = new ControllerSettingsViewModel(settings, settingsService, _controllerHost)
        {
            Permissions = controllerPermissions,
            Pairing = aiMenuPairing,
            // Control off or the pairing changed: the request running now stops (Codex review H2).
            AuthorizationChanged = controllerDispatcher.CancelRunning
        };

        controllerDispatcher.Activity += controllerSettings.Record;
        controllerDispatcher.Activity += controllerToolViewModel.OnActivity;
        controllerSettingsForTool = controllerSettings;
        controllerApprovals.Reveal = ControllerApprovalReveal.For(viewModel, Operations.Navigation!, windowOperations);
        translationToolViewModel.Settings.Controller = controllerSettings;
        // Settings → AI spending & privacy: follows the shared record (changes here, in AI Menu or by requests).
        var aiSpendingSettings = new AiSpendingSettingsViewModel(aiSpending, aiClient, settings, settingsService);
        aiSpendingSettings.Refresh();
        translationToolViewModel.Settings.AiSpending = aiSpendingSettings;
        _aiSpendingWatcher.Changed += (_, _) => uiDispatcher.BeginInvoke(aiSpendingSettings.Refresh);
        aiClient.SpendingWarning += (_, warning) => uiDispatcher.BeginInvoke(() => aiSpendingSettings.ShowWarning(warning));
        var controllerHost = _controllerHost;
        coordinator.StopExternalControl = () => controllerHost.ApplyAsync(false);
        _instance?.ListenForActivation(() => uiDispatcher.BeginInvoke(coordinator.ShowForSecondLaunch));

        MainWindow = toolbarWindow;
        coordinator.ShowToolbar();
        _ = _controllerHost.ApplyAsync(settings.Controller.Enabled);
    }

    private QuickChatFloatingComposerPresenter? _floatingComposer;
    private QuickChatFloatingComposerPresenter? _floatingController;

    protected override void OnExit(ExitEventArgs e)
    {
        _floatingComposer?.Dispose();
        _floatingController?.Dispose();
        // Normally stopped by the exit workflow already; nothing listens after this point.
        _ = _controllerHost?.ApplyAsync(false);
        _instance?.Dispose();
        _instance = null;
        // After the exit workflow saved the reading position: close any open PDF, then PDFium.
        _pdfEngine?.Dispose();
        _notesReaderState?.Dispose();
        _localOcrService?.Dispose();
        _aiSpendingWatcher?.Dispose();
        // Cancels anything still in flight and releases the shared connection pool.
        _aiClient?.Dispose();
        base.OnExit(e);
    }
}
