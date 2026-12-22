using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.Ai;
using FloatingTools.App.Notes.Import;
using FloatingTools.App.Notes.Persistence;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Pdf;
using NotesTextDefaults = FloatingTools.App.Notes.Formatting.NotesTextDefaults;

namespace FloatingTools.App.ViewModels;

public sealed record LinkTokenCommitResult(
    IReadOnlyList<NoteLinkItem> AcceptedItems,
    string InvalidDraft);

public partial class NotesToolViewModel : ObservableObject
{
    public const double MinimumImageWidth = 60;
    private const int MaximumUndoOperationsPerNote = 30;

    private readonly INotesStore _store;
    private readonly INotesImageStore _imageStore;
    private readonly IClipboardService _clipboardService;
    private readonly INoteLinkLauncher _linkLauncher;
    private readonly INoteExportService _exportService;
    private readonly INoteImportService _importService;
    private readonly INotesDocumentStore _documentStore;
    private readonly INoteDocumentService _documentService;
    private readonly INotePdfEngine? _pdfEngine;
    private readonly INotesReaderStateStore _readerState;
    private readonly IScreenImageCaptureService _screenImageCaptureService;
    private readonly Func<DateTimeOffset> _now;
    private readonly NoteCollectionViewModel _collection;
    private readonly ActiveNoteEditor _activeNoteEditor;
    private readonly ObservableCollection<NoteBlock> _emptyBlocks = [];

    [ObservableProperty]
    private NoteDocument? _activeNote;

    public NotesToolViewModel(
        INotesStore store,
        TimeSpan? debounceDelay = null,
        Func<DateTimeOffset>? now = null,
        INotesImageStore? imageStore = null,
        IClipboardService? clipboardService = null,
        INoteLinkLauncher? linkLauncher = null,
        INoteExportService? exportService = null,
        IScreenImageCaptureService? screenImageCaptureService = null,
        NotesDefaultsViewModel? defaults = null,
        INoteImportService? importService = null,
        INotesDocumentStore? documentStore = null,
        INoteDocumentService? documentService = null,
        INotePdfEngine? pdfEngine = null,
        INotesReaderStateStore? readerState = null,
        NoteAiAssistant? ai = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        var resolvedDebounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(850);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _activeNoteEditor = new ActiveNoteEditor(resolvedDebounceDelay);
        _imageStore = imageStore ?? new NullNotesImageStore();
        _clipboardService = clipboardService ?? new NullClipboardService();
        _linkLauncher = linkLauncher ?? new NullNoteLinkLauncher();
        _exportService = exportService ?? new NullNoteExportService();
        _importService = importService ?? new NullNoteImportService();
        _documentStore = documentStore ?? new NullNotesDocumentStore();
        _documentService = documentService ?? new NullNoteDocumentService();
        _pdfEngine = pdfEngine;
        _readerState = readerState ?? new NullNotesReaderStateStore();
        Ai = ai;
        Defaults = defaults ?? NotesDefaultsViewModel.Detached();
        _screenImageCaptureService = screenImageCaptureService
            ?? new UnavailableScreenImageCaptureService();
        _activeNoteEditor.NoteMutated += note => MarkNoteChanged(note);
        _activeNoteEditor.NotePropertyChanged += OnTrackedNoteChanged;
        _activeNoteEditor.UndoHistoryChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanUndoDocumentOperation));
            OnPropertyChanged(nameof(CanRedoDocumentOperation));
        };
        _activeNoteEditor.SelectedImageChanged += (_, _) => OnPropertyChanged(nameof(SelectedImageBlock));
        _collection = new NoteCollectionViewModel(
            _now, () => ActiveNote, note => ResolveForLeavingAsync(note), SetActive,
            note =>
            {
                InitializeImagePaths(note);
                _activeNoteEditor.Subscribe(note);
            },
            _activeNoteEditor.Subscribe, _activeNoteEditor.Unsubscribe, IsMeaningful,
            UpdateAutomaticTitle, _activeNoteEditor.GetAssetNames, _activeNoteEditor.DiscardUndoHistory,
            assets => DeleteUnreferencedAssetsAsync(assets), () => SaveSnapshotAsync());
        _collection.PropertyChanged += (_, args) =>
        {
            OnPropertyChanged(args.PropertyName);
            if (args.PropertyName is nameof(SearchQuery) or nameof(NoteCollectionViewModel.FilteredNotes))
                OnPropertyChanged(nameof(FilteredNotes));
            if (args.PropertyName is nameof(NoteCollectionViewModel.RenamingNote))
                OnPropertyChanged(nameof(RenamingNote));
            // The order Previous/Next follow is the list as the user last saw it: a new search,
            // or the overview opening again, takes the list's order anew.
            if (args.PropertyName is nameof(SearchQuery) || args.PropertyName is nameof(IsMenuOpen) && IsMenuOpen)
                InvalidateNavigation();
        };
        _collection.Notes.CollectionChanged += (_, _) => InvalidateNavigation();
    }

    // ------------------------------------------------------------------ the note's dates

    /// <summary>The note's creation date for the footer ("Created Nov 16, 2026"); its modification date when creation was never recorded.</summary>
    public string ActiveDateText => ActiveNote is { } note ? NoteDates.Line(note, UiCulture) : string.Empty;

    /// <summary>Created and last modified, with times (the date's tooltip).</summary>
    public string ActiveDateDetails => ActiveNote is { } note ? NoteDates.Details(note, UiCulture, CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>The footer shows the date when it has nothing more important to say (temporary note, read-only, load failure).</summary>
    public bool ShowsActiveDate => ActiveNote is { IsTemporary: false } && !IsReadOnly && !HasLoadFailure && ActiveDateText.Length > 0;

    private void RefreshActiveDates()
    {
        OnPropertyChanged(nameof(ActiveDateText));
        OnPropertyChanged(nameof(ActiveDateDetails));
        OnPropertyChanged(nameof(ShowsActiveDate));
    }

    partial void OnUiCultureChanged(CultureInfo value) => RefreshActiveDates();

    /// <summary>
    /// Notes follows the app language: the structure around the document mirrors (right to left for
    /// Hebrew), dates and the interface's own words switch, and a note's content keeps its own direction.
    /// </summary>
    partial void OnApplicationLanguageChanged(ApplicationDisplayLanguage value)
    {
        var hebrew = value == ApplicationDisplayLanguage.Hebrew;
        UiFlowDirection = hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        UiCulture = CultureInfo.GetCultureInfo(hebrew ? "he-IL" : "en-US");
        FloatingTools.App.Notes.NotesTextSource.Instance.Language = value;
        OnPropertyChanged(nameof(ActiveTitle));
    }

    // ------------------------------------------------------------------ Previous / Next note

    // The notes list (search applied, most recently modified first) as it was when the user came
    // to this note. Editing a note moves it to the top of the list; Previous/Next keep the order
    // the user was walking through, so the next note is still the one below in what they saw.
    private List<NoteDocument>? _navigationOrder;

    private void InvalidateNavigation()
    {
        _navigationOrder = [.. FilteredNotes];
        OnPropertyChanged(nameof(CanGoToPreviousNote));
        OnPropertyChanged(nameof(CanGoToNextNote));
    }

    private NoteDocument? Neighbour(int step)
    {
        if (ActiveNote is not { } active) return null;
        var order = _navigationOrder ??= [.. FilteredNotes];
        var index = order.IndexOf(active);
        if (index < 0) return null; // a temporary or not yet kept note is not in the list
        for (var position = index + step; position >= 0 && position < order.Count; position += step)
            if (Notes.Contains(order[position])) return order[position]; // a note deleted since is skipped
        return null;
    }

    public bool CanGoToPreviousNote => Neighbour(-1) is not null;

    public bool CanGoToNextNote => Neighbour(+1) is not null;

    /// <summary>The note above this one in the list; pending changes are saved first, as when a note is chosen in the list.</summary>
    public Task GoToPreviousNoteAsync() => Neighbour(-1) is { } note ? SelectNoteAsync(note) : Task.CompletedTask;

    /// <summary>The note below this one in the list.</summary>
    public Task GoToNextNoteAsync() => Neighbour(+1) is { } note ? SelectNoteAsync(note) : Task.CompletedTask;

    /// <summary>
    /// Notes AI for selected text (the AI button of the formatting toolbar). Null: no AI in this
    /// Notes instance, and the button is not shown.
    /// </summary>
    public NoteAiAssistant? Ai { get; }

    /// <summary>The Notes settings, shown on the Notes Settings page (N7).</summary>
    public NotesDefaultsViewModel Defaults { get; }

    /// <summary>
    /// Which page fills the Notes area below the header: the note, or the Notes Settings page
    /// (the same internal-page pattern as Translation, Quick Chat and Calendar).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage), nameof(IsReaderPage))]
    private NotesPage _currentPage;

    public bool IsSettingsPage => CurrentPage == NotesPage.Settings;

    /// <summary>The internal PDF reader fills the Notes area (N11).</summary>
    public bool IsReaderPage => CurrentPage == NotesPage.Reader;

    /// <summary>
    /// The direction of the Notes interface itself — the overview's rows, the header — as
    /// opposed to each note's content, which keeps its own reading direction. The Notes UI is
    /// the app language, as Calendar's layout does: left to right in English, mirrored for Hebrew.
    /// </summary>
    [ObservableProperty]
    private FlowDirection _uiFlowDirection = FlowDirection.LeftToRight;

    /// <summary>The language of the Notes interface's own words and dates (the app language; see <see cref="UiFlowDirection"/>).</summary>
    [ObservableProperty]
    private CultureInfo _uiCulture = CultureInfo.GetCultureInfo("en-US");

    /// <summary>
    /// The app's interface language (Settings → language). Parts of Notes that already speak
    /// both languages follow it: the formula shortcuts guide opens in it.
    /// </summary>
    [ObservableProperty]
    private ApplicationDisplayLanguage _applicationLanguage = ApplicationDisplayLanguage.English;

    public ObservableCollection<NoteDocument> Notes => _collection.Notes;
    public string SearchQuery { get => _collection.SearchQuery; set => _collection.SearchQuery = value; }
    public bool IsMenuOpen { get => _collection.IsMenuOpen; set => _collection.IsMenuOpen = value; }
    public NoteDocument? RenamingNote { get => _collection.RenamingNote; set => _collection.RenamingNote = value; }
    public string RenameText { get => _collection.RenameText; set => _collection.RenameText = value; }

    public ObservableCollection<NoteBlock> ActiveBlocks =>
        ActiveNote?.Blocks ?? _emptyBlocks;

    public ImageNoteBlock? SelectedImageBlock
    {
        get => _activeNoteEditor.SelectedImageBlock;
        set => _activeNoteEditor.SelectImage(value);
    }

    public bool CanUndoDocumentOperation => ActiveNote is { } note && _activeNoteEditor.CanUndoDocumentOperation(note);
    public bool CanRedoDocumentOperation => ActiveNote is { } note && _activeNoteEditor.CanRedoDocumentOperation(note);

    // Compatibility surface for the existing plain-text ViewModel tests and callers.
    // Rich Notes UI binds directly to individual TextNoteBlock instances.
    public string Content
    {
        get => ActiveNote is null ? string.Empty : GetTextContent(ActiveNote);
        set
        {
            if (ActiveNote is null || value == Content)
            {
                return;
            }

            var textBlock = ActiveNote.Blocks.OfType<TextNoteBlock>().FirstOrDefault();
            if (textBlock is null)
            {
                textBlock = new TextNoteBlock();
                ActiveNote.Blocks.Insert(0, textBlock);
            }

            textBlock.Text = value;
        }
    }

    public IReadOnlyList<NoteDocument> FilteredNotes => _collection.FilteredNotes;

    public bool IsTemporary => ActiveNote?.IsTemporary == true;

    public string ActiveTitle => ActiveNote switch
    {
        { IsTemporary: true } => FloatingTools.App.Notes.NotesStrings.For(ApplicationLanguage).TemporaryNote,
        { } note => note.Title,
        _ => NoteTitleGenerator.UntitledTitle
    };

    public static bool ShouldPersist(NoteDocument note) =>
        !note.IsTemporary
        && (note.HasManualTitle
            || note.Blocks.OfType<TextNoteBlock>().Any(block =>
                !string.IsNullOrWhiteSpace(block.Text))
        || note.Blocks.OfType<ImageNoteBlock>().Any(block =>
            !string.IsNullOrWhiteSpace(block.AssetFileName))
        || note.Blocks.OfType<LinkListNoteBlock>().Any(block => block.Items.Count > 0)
        || note.Blocks.OfType<FormulaNoteBlock>().Any(block => !string.IsNullOrWhiteSpace(block.Source))
        || note.Blocks.OfType<DocumentNoteBlock>().Any()
        || note.Blocks.OfType<TableNoteBlock>().Any()
        // What a newer build wrote is content even when this build cannot see it.
        || NotesCompatibility.HasPreservedContent(note));

    /// <summary>
    /// Set when the notes file exists but could not be read. Nothing is saved for the
    /// rest of the session, so the unreadable file is never replaced.
    /// </summary>
    public NotesLoadException? LoadFailure { get; private set; }

    public bool HasLoadFailure => LoadFailure is not null;

    /// <summary>
    /// The notes file declares a newer major format: the notes are shown, but nothing can
    /// be changed or saved, and the file is never written.
    /// </summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>The inverse of <see cref="IsReadOnly"/> (for enabling edit controls).</summary>
    public bool CanEdit => !IsReadOnly;

    // Root properties written by a newer build, written back with every save.
    private Dictionary<string, System.Text.Json.JsonElement>? _rootExtensionData;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        NotesStorageState state;
        try
        {
            state = await _store.LoadAsync(cancellationToken);
        }
        catch (NotesLoadException exception)
        {
            LoadFailure = exception;
            OnPropertyChanged(nameof(LoadFailure));
            OnPropertyChanged(nameof(HasLoadFailure));
            state = new NotesStorageState();
        }

        _rootExtensionData = state.ExtensionData;
        if (state.IsReadOnlyFutureFormat)
        {
            IsReadOnly = true;
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(CanEdit));
        }

        foreach (var note in state.Notes)
        {
            InitializeImagePaths(note);
            if (!ShouldPersist(note))
            {
                continue;
            }

            // Automatic titles follow the current title policy (N7); a manual title never changes.
            if (!note.HasManualTitle) note.Title = NoteTitlePolicy.AutomaticTitle(note);

            _activeNoteEditor.Subscribe(note);
            Notes.Add(note);
        }

        var active = state.LastOpenedNoteId is Guid id
            ? Notes.FirstOrDefault(note => note.Id == id)
            : null;
        active ??= Notes.OrderByDescending(note => note.UpdatedAt).FirstOrDefault();
        if (active is null)
        {
            active = CreateNote(isTemporary: false);
            EnsureSavedMembership(active);
        }

        SetActive(active);
        await SaveSnapshotAsync(cancellationToken);
    }

    [RelayCommand]
    private void ToggleMenu() => _collection.ToggleMenu();

    /// <summary>From the overview to the Notes Settings page: the page takes the overview's place.</summary>
    [RelayCommand]
    private void OpenSettings()
    {
        if (IsMenuOpen) _collection.ToggleMenu(); // closes it, ending a rename in progress
        CurrentPage = NotesPage.Settings;
    }

    /// <summary>Raised to show the formula shortcuts guide (its view opens it under its button).</summary>
    public event EventHandler? FormulaGuideRequested;

    /// <summary>Notes settings with the formula shortcuts guide open (the Controller's page.open formula_guide).</summary>
    public void ShowFormulaGuide()
    {
        OpenSettings();
        FormulaGuideRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Back from the Settings page to the note the user was in (N7D): the overview was only the
    /// way there. Without a note to show (none could be loaded), back to the overview instead.
    /// The overview keeps its search and scroll for the next time it opens.
    /// </summary>
    [RelayCommand]
    private void BackToNote()
    {
        if (ActiveNote is null) IsMenuOpen = true; // first, so the overview is there when the page goes
        else if (IsMenuOpen) _collection.ToggleMenu();
        CurrentPage = NotesPage.Note;
    }

    // Anything that shows a note leaves the Settings page.
    private void ShowNotePage() => CurrentPage = NotesPage.Note;

    [RelayCommand]
    private Task NewNoteAsync()
    {
        if (IsReadOnly) return Task.CompletedTask;
        ShowNotePage();
        return _collection.NewNoteAsync();
    }

    /// <summary>
    /// The Controller's new note: New note, with the step's authority asked again right before the
    /// note is created (after the open note was saved). Null when Notes cannot be changed.
    /// </summary>
    public async Task<NoteDocument?> CreateNoteForStepAsync(Services.Controller.ControllerStepAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        if (IsReadOnly) return null;
        authority.ThrowIfRevoked();
        ShowNotePage();
        return await _collection.NewNoteAsync(authority);
    }

    /// <summary>
    /// The Controller's open note: selecting it, with the step's authority asked again right before
    /// the note is selected (after the open note was saved).
    /// </summary>
    public Task SelectNoteForStepAsync(NoteDocument note, Services.Controller.ControllerStepAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(authority);
        authority.ThrowIfRevoked();
        ShowNotePage();
        return _collection.SelectNoteAsync(note, authority);
    }

    [RelayCommand]
    private Task NewTemporaryNoteAsync()
    {
        if (IsReadOnly) return Task.CompletedTask;
        ShowNotePage();
        return _collection.NewTemporaryNoteAsync();
    }

    [RelayCommand]
    private async Task KeepTemporaryNoteAsync()
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        await _collection.KeepTemporaryNoteAsync();
        OnPropertyChanged(nameof(IsTemporary));
        OnPropertyChanged(nameof(ActiveTitle));
        RefreshActiveDates();
        InvalidateNavigation();
    }

    [RelayCommand]
    private Task SelectNoteAsync(NoteDocument? note)
    {
        if (note is not null) ShowNotePage();
        return _collection.SelectNoteAsync(note);
    }

    [RelayCommand]
    private void BeginRename(NoteDocument? note)
    {
        if (!IsReadOnly) _collection.BeginRename(note);
    }

    [RelayCommand]
    private async Task SaveRenameAsync()
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        await _collection.SaveRenameAsync();
        OnPropertyChanged(nameof(ActiveTitle));
        RefreshActiveDates();
    }

    [RelayCommand]
    private void CancelRename() => _collection.CancelRename();

    [RelayCommand]
    private Task DeleteNoteAsync(NoteDocument? note) => DeleteNotesAsync([note]);

    [RelayCommand]
    private Task ExportNotePdfAsync(NoteDocument? note) =>
        ExportNoteAsync(note, NoteExportFormat.Pdf);

    [RelayCommand]
    private Task ExportNoteWordAsync(NoteDocument? note) =>
        ExportNoteAsync(note, NoteExportFormat.Word);

    [RelayCommand]
    private Task ExportNoteMarkdownAsync(NoteDocument? note) =>
        ExportNoteAsync(note, NoteExportFormat.Markdown);

    /// <summary>
    /// N8: Import Markdown… — the file the user picks becomes one new, ordinary note (read
    /// once, off the UI thread; never kept, linked or written). A file that cannot be imported
    /// leaves everything as it was and says why.
    /// </summary>
    [RelayCommand]
    private async Task ImportMarkdownAsync()
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        var path = await _importService.PickImportFileAsync();
        if (string.IsNullOrWhiteSpace(path)) return;
        if (HtmlImport.IsHtmlFile(path))
        {
            await ImportHtmlAsync(path);
            return;
        }

        MarkdownImportResult result;
        try
        {
            result = await MarkdownImport.ReadAsync(path, new MarkdownImportOptions(NotesTextDefaults.Shared.Value.Points, FormulaValidator()));
        }
        catch (NoteImportException exception)
        {
            _importService.ShowImportFailed(System.IO.Path.GetFileName(path), exception.Message);
            return;
        }

        ShowNotePage();
        await _collection.AddImportedNoteAsync(result.Blocks, MarkdownImport.FallbackTitle(path));
    }

    /// <summary>
    /// N14: an HTML file as one new note. Pictures embedded in the page are decoded here and
    /// saved through the Notes image store (a picture that does not decode is left out); the
    /// page's &lt;title&gt; names the note.
    /// </summary>
    private async Task ImportHtmlAsync(string path)
    {
        HtmlImportResult result;
        try
        {
            result = await HtmlImport.ReadAsync(path, new MarkdownImportOptions(NotesTextDefaults.Shared.Value.Points, FormulaValidator()));
        }
        catch (NoteImportException exception)
        {
            _importService.ShowImportFailed(System.IO.Path.GetFileName(path), exception.Message);
            return;
        }

        var blocks = new List<NoteBlock>();
        foreach (var block in result.Blocks)
        {
            if (block is ImageNoteBlock image && result.Images.TryGetValue(image, out var bytes))
            {
                if (await StoreImportedImageAsync(image, bytes)) blocks.Add(image);
                continue;
            }

            blocks.Add(block);
        }

        ShowNotePage();
        var note = await _collection.AddImportedNoteAsync(blocks, HtmlImport.TitleFor(result, path));
        if (!string.IsNullOrWhiteSpace(result.Title) && blocks.Count > 0)
        {
            note.Title = result.Title;
            note.HasManualTitle = true;
            OnPropertyChanged(nameof(ActiveTitle));
            await SaveNowAsync();
        }
    }

    private async Task<bool> StoreImportedImageAsync(ImageNoteBlock image, byte[] bytes)
    {
        try
        {
            using var stream = new System.IO.MemoryStream(bytes);
            var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
            if (frame.PixelWidth > 16_384 || frame.PixelHeight > 16_384) return false;
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
            using var png = new System.IO.MemoryStream();
            encoder.Save(png);
            var stored = await _imageStore.ImportPngAsync(png.ToArray());
            image.AssetFileName = stored.AssetFileName;
            image.AssetPath = stored.AbsolutePath;
            image.NaturalWidth = stored.NaturalWidth;
            image.NaturalHeight = stored.NaturalHeight;
            image.DisplayWidth = stored.NaturalWidth;
            return true;
        }
        catch (Exception exception) when (exception is NotSupportedException or System.IO.IOException or ArgumentException
            or InvalidOperationException or System.IO.FileFormatException or UnauthorizedAccessException)
        {
            return false; // a damaged picture: the rest of the page is still imported
        }
    }

    // An imported formula is one Notes can draw — checked by the editor's own renderer, on
    // the UI thread it belongs to (the import itself runs on a worker thread).
    private static Func<string, bool> FormulaValidator()
    {
        var context = SynchronizationContext.Current;
        static bool Draws(string latex) => InlineFormulaRendering.Render(latex, 20).IsRendered;
        return context is null
            ? Draws
            : latex =>
            {
                var draws = false;
                context.Send(_ => draws = Draws(latex), null);
                return draws;
            };
    }

    private async Task ExportNoteAsync(NoteDocument? note, NoteExportFormat format)
    {
        if (note is null)
        {
            return;
        }

        await _exportService.ExportAsync(note, format);
    }

    public async Task<TextNoteBlock?> InsertClipboardImageAsync(
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        byte[] pngBytes,
        double availableWidth,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        var image = await Task.Run(
            () => _imageStore.ImportPngAsync(pngBytes, cancellationToken),
            cancellationToken);
        return await InsertManagedImageIntoTextAsync(
            target,
            selectionStart,
            selectionLength,
            image,
            availableWidth,
            cancellationToken);
    }

    public async Task<TextNoteBlock?> InsertClipboardImageAfterBlockAsync(
        NoteBlock target,
        byte[] pngBytes,
        double availableWidth,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        var image = await Task.Run(
            () => _imageStore.ImportPngAsync(pngBytes, cancellationToken),
            cancellationToken);
        return await InsertManagedImageAfterBlockAsync(
            target,
            image,
            availableWidth,
            cancellationToken);
    }

    public async Task<TextNoteBlock?> InsertImageFileAsync(
        NoteBlock target,
        int? textPosition,
        string sourcePath,
        double availableWidth,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        var image = await Task.Run(
            () => _imageStore.ImportFileAsync(sourcePath, cancellationToken),
            cancellationToken);
        if (target is TextNoteBlock textBlock)
        {
            return await InsertManagedImageIntoTextAsync(
                textBlock,
                textPosition ?? textBlock.Text.Length,
                0,
                image,
                availableWidth,
                cancellationToken, ImageTitlePolicy.FromFile(sourcePath));
        }

        return await InsertManagedImageAfterBlockAsync(
            target,
            image,
            availableWidth,
            cancellationToken, ImageTitlePolicy.FromFile(sourcePath));
    }

    [ObservableProperty]
    private bool _isCapturingImage;

    /// <summary>
    /// Captures a screen region into the note that was active when the action started,
    /// at <paramref name="target"/>. Cancelled or failed captures, and a note or target
    /// that is no longer valid, insert nothing, leave no asset, and record no history.
    /// </summary>
    public async Task<ImageNoteBlock?> CaptureImageAsync(
        NotesImageInsertionTarget target,
        double availableWidth,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        ArgumentNullException.ThrowIfNull(target);
        if (IsCapturingImage || ActiveNote is not { } note) return null;

        IsCapturingImage = true;
        try
        {
            using var capture = await _screenImageCaptureService.CaptureImageAsync(cancellationToken);
            if (capture.Status != ScreenImageCaptureStatus.Captured
                || capture.Image is not { } pixels
                || !ReferenceEquals(ActiveNote, note))
            {
                return null;
            }

            var png = await Task.Run(() => CapturedImagePng.Encode(pixels.Data), cancellationToken);
            if (!ReferenceEquals(ActiveNote, note)) return null;
            var title = ImageTitlePolicy.NextScreenshotTitle(note);
            var managed = await Task.Run(
                () => _imageStore.ImportPngAsync(png, cancellationToken),
                cancellationToken);
            var result = await CommitManagedImageAsync(
                note, target, managed, availableWidth, title, cancellationToken);
            if (result is null) return null;

            SelectImage(result.ImageBlock);
            return result.ImageBlock;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            IsCapturingImage = false;
        }
    }

    public async Task RenameImageAsync(ImageNoteBlock image, string? title)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is not { } note) return;
        var assets = _activeNoteEditor.RenameImage(note, image, title, MaximumUndoOperationsPerNote);
        if (assets is null) return;
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync();
        await DeleteUnreferencedAssetsAsync(assets, default);
    }

    public async Task ToggleImageCollapsedAsync(ImageNoteBlock image)
    {
        if (ActiveNote is not { } note || !note.Blocks.Contains(image)) return;
        image.IsCollapsed = !image.IsCollapsed;
        // View state is saved without changing revisions or automatic note titles.
        if (!note.IsTemporary) await SaveSnapshotAsync();
    }

    public void SelectImage(ImageNoteBlock? image)
    {
        // One structural selection at a time: any image selection change, including
        // "select nothing" after undo, redo, a note switch, or a page click, also
        // leaves a selected formula.
        SetSelectedFormula(null);
        SetSelectedDocument(null);
        _activeNoteEditor.SelectImage(image);
    }

    public FormulaNoteBlock? SelectedFormulaBlock { get; private set; }

    public void SelectFormula(FormulaNoteBlock? formula)
    {
        if (formula is not null && !ActiveBlocks.Contains(formula)) return;
        _activeNoteEditor.SelectImage(null);
        SetSelectedDocument(null);
        SetSelectedFormula(formula);
    }

    /// <summary>A selected document card (N9): structural, like a selected image or formula.</summary>
    public DocumentNoteBlock? SelectedDocumentBlock { get; private set; }

    public void SelectDocument(DocumentNoteBlock? document)
    {
        if (document is not null && !ActiveBlocks.Contains(document)) return;
        _activeNoteEditor.SelectImage(null);
        SetSelectedFormula(null);
        SetSelectedDocument(document);
    }

    private void SetSelectedDocument(DocumentNoteBlock? document)
    {
        if (ReferenceEquals(SelectedDocumentBlock, document)) return;
        if (SelectedDocumentBlock is { } previous) previous.IsSelected = false;
        SelectedDocumentBlock = document;
        if (document is not null) document.IsSelected = true;
        OnPropertyChanged(nameof(SelectedDocumentBlock));
    }

    // ------------------------------------------------------------------ documents (N9)

    private bool _addingDocument;

    /// <summary>True while a PDF is being added (the picker is open or its copy is being made).</summary>
    public bool IsAddingDocument => _addingDocument;

    /// <summary>
    /// Add PDF…: the user picks a PDF, a copy of it goes into the Notes asset store (streamed,
    /// off the UI thread, atomically), and only then a document block appears at
    /// <paramref name="target"/> as one undoable step. Cancelling changes nothing; a failure
    /// leaves the note and the original file as they were and says why. A second request
    /// while one is in progress is ignored.
    /// </summary>
    public async Task<DocumentNoteBlock?> AddPdfDocumentAsync(
        NotesImageInsertionTarget target,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly || _addingDocument || ActiveNote is not { } note) return null;
        _addingDocument = true;
        OnPropertyChanged(nameof(IsAddingDocument));
        try
        {
            var path = await _documentService.PickPdfAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(path)) return null;

            ManagedNoteDocument managed;
            try
            {
                managed = await Task.Run(() => _documentStore.ImportPdfAsync(path, cancellationToken), cancellationToken);
            }
            catch (NoteDocumentException exception)
            {
                _documentService.ShowProblem($"Could not add “{System.IO.Path.GetFileName(path)}”. {exception.Message}");
                return null;
            }

            return await CommitDocumentAsync(note, target, managed, cancellationToken);
        }
        finally
        {
            _addingDocument = false;
            OnPropertyChanged(nameof(IsAddingDocument));
        }
    }

    // The copy exists; the block is created only if its note and target are still there.
    private async Task<DocumentNoteBlock?> CommitDocumentAsync(
        NoteDocument expectedNote,
        NotesImageInsertionTarget target,
        ManagedNoteDocument managed,
        CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(ActiveNote, expectedNote) || IsReadOnly)
        {
            await DeleteImportedAssetAsync(managed.AssetFileName, CancellationToken.None);
            return null;
        }

        var document = new DocumentNoteBlock
        {
            AssetFileName = managed.AssetFileName,
            FileName = managed.FileName,
            Kind = DocumentNoteBlock.PdfKind,
            Size = managed.Size
        };
        InitializeDocument(document);
        DocumentInsertionResult? result;
        try
        {
            result = target switch
            {
                NotesImageInsertionTarget.Text text => _activeNoteEditor.InsertDocumentIntoText(
                    expectedNote, text.Block, text.SelectionStart, text.SelectionLength, document, MaximumUndoOperationsPerNote),
                NotesImageInsertionTarget.AfterBlock after => _activeNoteEditor.InsertDocumentAfterBlock(
                    expectedNote, after.Block, document, MaximumUndoOperationsPerNote),
                NotesImageInsertionTarget.Boundary boundary => _activeNoteEditor.InsertDocumentBeforeBlock(
                    expectedNote, boundary.Before, document, MaximumUndoOperationsPerNote),
                _ => null
            };
        }
        catch
        {
            await DeleteImportedAssetAsync(managed.AssetFileName, CancellationToken.None);
            throw;
        }

        if (result is null)
        {
            await DeleteImportedAssetAsync(managed.AssetFileName, CancellationToken.None);
            return null;
        }

        MarkNoteChanged(result.Note, scheduleSave: false);
        SelectDocument(document);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        return document;
    }

    /// <summary>
    /// Open externally: the note's own copy (never the original file) is checked and handed
    /// to Windows, which opens it with the default app for PDFs. Only ever called for an
    /// explicit user action. A missing or unreadable copy, or no app for PDFs, is told briefly.
    /// </summary>
    public async Task<bool> OpenDocumentExternallyAsync(
        DocumentNoteBlock document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!ActiveBlocks.Contains(document)) return false;
        InitializeDocument(document);
        if (!document.IsAvailable || _documentStore.Resolve(document.AssetFileName) is not { } path)
        {
            _documentService.ShowProblem($"“{document.DisplayName}” is not available: its copy in Notes was not found.");
            return false;
        }

        try
        {
            await using (new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
            {
            }
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
            _documentService.ShowProblem($"“{document.DisplayName}” could not be read.");
            return false;
        }

        switch (await _documentService.OpenAsync(path, cancellationToken))
        {
            case NoteDocumentLaunchResult.Opened:
                return true;
            case NoteDocumentLaunchResult.NoHandler:
                _documentService.ShowProblem("No app is set to open PDF files. Install a PDF reader or choose a default app for PDF files in Windows Settings.");
                return false;
            default:
                _documentService.ShowProblem($"Windows could not open “{document.DisplayName}”.");
                return false;
        }
    }

    // ------------------------------------------------------------------ N11: the internal reader

    /// <summary>The document open in the internal reader, while <see cref="IsReaderPage"/>.</summary>
    [ObservableProperty]
    private NotePdfReaderViewModel? _activeReader;

    /// <summary>Whether this build can read documents inside FloatingTools (a PDF engine is present).</summary>
    public bool CanReadDocuments => _pdfEngine is not null;

    /// <summary>Raised after the reader closed (Back, another note, exit), with the document it showed.</summary>
    public event EventHandler<DocumentNoteBlock>? ReaderClosed;

    /// <summary>
    /// Opens a document of the active note in the internal reader. Only the Notes-owned copy is
    /// opened, through the document store (never a path from the note). Reading changes nothing
    /// in the note, so it works in read-only Notes too.
    /// </summary>
    public async Task<NotePdfReaderViewModel?> OpenDocumentInReaderAsync(DocumentNoteBlock document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_pdfEngine is null || !ActiveBlocks.Contains(document)) return null;
        InitializeDocument(document);
        if (!document.IsAvailable || _documentStore.Resolve(document.AssetFileName) is not { } path)
        {
            _documentService.ShowProblem($"“{document.DisplayName}” is not available: its copy in Notes was not found.");
            return null;
        }

        if (ActiveReader is not null) await CloseReaderAsync();
        SetSelectedDocument(document);
        var reader = new NotePdfReaderViewModel(document, path, _pdfEngine, _readerState, _clipboardService,
            openExternally: target => OpenDocumentExternallyAsync(target), back: () => CloseReaderAsync());
        ActiveReader = reader;
        if (IsMenuOpen) _collection.ToggleMenu();
        CurrentPage = NotesPage.Reader;
        await reader.LoadAsync();
        return reader;
    }

    /// <summary>Back to the note: saves the reading position and closes the document.</summary>
    public async Task CloseReaderAsync()
    {
        var reader = ActiveReader;
        ActiveReader = null;
        if (CurrentPage == NotesPage.Reader) CurrentPage = NotesPage.Note;
        if (reader is null) return;
        await reader.DisposeAsync();
        ReaderClosed?.Invoke(this, reader.Document);
    }

    // Leaving the reader page any other way (another note, Settings) closes the reader too.
    partial void OnCurrentPageChanged(NotesPage oldValue, NotesPage newValue)
    {
        if (oldValue != NotesPage.Reader || newValue == NotesPage.Reader || ActiveReader is not { } reader) return;
        ActiveReader = null;
        _ = CloseDetachedReaderAsync(reader);
    }

    private async Task CloseDetachedReaderAsync(NotePdfReaderViewModel reader)
    {
        await reader.DisposeAsync();
        ReaderClosed?.Invoke(this, reader.Document);
    }

    /// <summary>Removes a document block as one undoable step; its copy stays while undo can bring it back.</summary>
    public async Task DeleteDocumentAsync(
        DocumentNoteBlock document,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly || ActiveNote is not { } note) return;
        if (_activeNoteEditor.DeleteDocument(note, document, MaximumUndoOperationsPerNote) is not { } result) return;
        if (ReferenceEquals(SelectedDocumentBlock, document)) SetSelectedDocument(null);
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets.Append(result.AssetFileName), cancellationToken);
    }

    // Where the copy is (only inside the asset store) and whether it is there.
    private void InitializeDocument(DocumentNoteBlock document)
    {
        var path = _documentStore.Resolve(document.AssetFileName);
        document.AssetPath = path ?? string.Empty;
        document.IsAvailable = path is not null && System.IO.File.Exists(path);
    }

    private void SetSelectedFormula(FormulaNoteBlock? formula)
    {
        if (ReferenceEquals(SelectedFormulaBlock, formula)) return;
        if (SelectedFormulaBlock is { } previous) previous.IsSelected = false;
        SelectedFormulaBlock = formula;
        if (formula is not null) formula.IsSelected = true;
        OnPropertyChanged(nameof(SelectedFormulaBlock));
    }

    // The formula created by the latest insertion, until its first source is committed.
    private (FormulaNoteBlock Block, ActiveNoteEditor.NoteUndoRecord Insertion)? _newFormula;

    public bool IsNewFormula(FormulaNoteBlock formula) =>
        _newFormula is { } pending && ReferenceEquals(pending.Block, formula);

    /// <summary>Inserts an empty formula at an insertion-zone boundary and opens its editor.</summary>
    public Task<FormulaNoteBlock?> InsertFormulaBeforeAsync(
        NoteBlock? anchor,
        CancellationToken cancellationToken = default) =>
        CommitFormulaInsertionAsync(
            note => _activeNoteEditor.InsertFormulaBeforeBlock(note, anchor, MaximumUndoOperationsPerNote),
            cancellationToken);

    /// <summary>Inserts an empty formula at a text caret or selection (split like an image paste).</summary>
    public Task<FormulaNoteBlock?> InsertFormulaIntoTextAsync(
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        CancellationToken cancellationToken = default) =>
        CommitFormulaInsertionAsync(
            note => _activeNoteEditor.InsertFormulaIntoText(
                note, target, selectionStart, selectionLength, MaximumUndoOperationsPerNote),
            cancellationToken);

    private async Task<FormulaNoteBlock?> CommitFormulaInsertionAsync(
        Func<NoteDocument, FormulaInsertionResult?> insert,
        CancellationToken cancellationToken)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        if (ActiveNote is not { } note || insert(note) is not { } result) return null;

        _newFormula = (result.Block, result.InsertionRecord);
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        BeginFormulaEdit(result.Block);
        return result.Block;
    }

    public void BeginFormulaEdit(FormulaNoteBlock formula)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (!ActiveBlocks.Contains(formula)) return;
        SelectImage(null);
        formula.SourceDraft = formula.Source;
        formula.IsEditing = true;
    }

    /// <summary>
    /// Ends editing and keeps the draft. A changed existing formula is one undo step;
    /// a new formula's first source belongs to its insertion step; a new formula left
    /// empty is taken back without leaving any history.
    /// </summary>
    public async Task<bool> CommitFormulaEditAsync(
        FormulaNoteBlock formula,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return false; // a newer format: nothing here may change
        if (!formula.IsEditing) return false;
        formula.IsEditing = false;
        if (ActiveNote is not { } note || !note.Blocks.Contains(formula)) return false;

        var source = formula.SourceDraft;
        if (IsNewFormula(formula))
        {
            var insertion = _newFormula!.Value.Insertion;
            _newFormula = null;
            if (string.IsNullOrWhiteSpace(source))
            {
                await DiscardNewFormulaAsync(note, formula, insertion, cancellationToken);
                return false;
            }

            if (_activeNoteEditor.CompleteInsertedFormula(note, formula, insertion, source) is not { } evicted)
                evicted = _activeNoteEditor.SetFormulaSource(note, formula, source, MaximumUndoOperationsPerNote) ?? [];
            await SaveFormulaChangeAsync(note, evicted, cancellationToken);
            return true;
        }

        if (_activeNoteEditor.SetFormulaSource(note, formula, source, MaximumUndoOperationsPerNote)
            is not { } evictedAssets)
        {
            return false;
        }

        await SaveFormulaChangeAsync(note, evictedAssets, cancellationToken);
        return true;
    }

    /// <summary>Discards the draft; the committed source is untouched.</summary>
    public async Task CancelFormulaEditAsync(
        FormulaNoteBlock formula,
        CancellationToken cancellationToken = default)
    {
        if (!formula.IsEditing) return;
        formula.IsEditing = false;
        formula.SourceDraft = formula.Source;
        if (!IsNewFormula(formula)) return;

        var insertion = _newFormula!.Value.Insertion;
        _newFormula = null;
        if (ActiveNote is { } note && note.Blocks.Contains(formula) && formula.Source.Length == 0)
            await DiscardNewFormulaAsync(note, formula, insertion, cancellationToken);
    }

    private async Task DiscardNewFormulaAsync(
        NoteDocument note,
        FormulaNoteBlock formula,
        ActiveNoteEditor.NoteUndoRecord insertion,
        CancellationToken cancellationToken)
    {
        if (_activeNoteEditor.TryDiscardInsertion(
                note, insertion, image => image.AssetPath = _imageStore.GetAbsolutePath(image.AssetFileName)))
        {
            OnPropertyChanged(nameof(ActiveBlocks));
            SelectImage(null);
            MarkNoteChanged(note, scheduleSave: false);
            await SaveSnapshotAsync(cancellationToken);
            return;
        }

        await DeleteFormulaAsync(formula, cancellationToken);
    }

    private async Task SaveFormulaChangeAsync(
        NoteDocument note,
        string[] evictedAssets,
        CancellationToken cancellationToken)
    {
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(evictedAssets, cancellationToken);
    }

    public async Task DeleteFormulaAsync(
        FormulaNoteBlock formula,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is not { } note
            || _activeNoteEditor.DeleteFormula(note, formula, MaximumUndoOperationsPerNote) is not { } evicted)
        {
            return;
        }

        if (IsNewFormula(formula)) _newFormula = null;
        if (ReferenceEquals(SelectedFormulaBlock, formula)) SetSelectedFormula(null);
        await SaveFormulaChangeAsync(note, evicted, cancellationToken);
    }

    /// <summary>Copies the formula's LaTeX source as plain text.</summary>
    public void CopyFormula(FormulaNoteBlock formula) => _clipboardService.SetText(formula.Source);

    public async Task CutFormulaAsync(
        FormulaNoteBlock formula,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        CopyFormula(formula);
        await DeleteFormulaAsync(formula, cancellationToken);
    }

    public void CopyTextBlock(TextNoteBlock block) =>
        _clipboardService.SetText(block.Text);

    public async Task<LinkListNoteBlock?> InsertLinkListBlockBeforeAsync(
        NoteBlock? anchor,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        if (ActiveNote is not { } note) return null;
        var result = _activeNoteEditor.InsertLinkListBlock(
            note, anchor, MaximumUndoOperationsPerNote);
        if (result is null) return null;

        MarkNoteChanged(result.Note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        return result.Block;
    }

    public LinkTokenCommitResult CommitLinkTokens(LinkListNoteBlock block, string input)
    {
        if (IsReadOnly) return new([], input); // a newer format: nothing here may change
        var result = _activeNoteEditor.CommitLinkTokens(
            block, input, MaximumUndoOperationsPerNote);
        return new(result.AcceptedItems, result.InvalidDraft);
    }

    public void CopyLinkItem(NoteLinkItem item) => _clipboardService.SetText(item.Url);

    public Task<bool> OpenLinkItemAsync(NoteLinkItem item, CancellationToken cancellationToken = default) =>
        _linkLauncher.TryOpenAsync(item.Url, cancellationToken);

    public async Task<bool> EditLinkItemAsync(
        LinkListNoteBlock block,
        NoteLinkItem item,
        string displayName,
        string url,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return false; // a newer format: nothing here may change
        if (_activeNoteEditor.EditLinkItem(
                block, item, displayName, url, MaximumUndoOperationsPerNote) is null) return false;
        await SaveNowAsync(cancellationToken);
        return true;
    }

    public async Task DeleteLinkItemAsync(
        LinkListNoteBlock block,
        NoteLinkItem item,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (_activeNoteEditor.DeleteLinkItem(block, item, MaximumUndoOperationsPerNote) is null) return;
        await SaveNowAsync(cancellationToken);
    }

    public async Task<bool> DeleteLastLinkItemOrBlockAsync(
        LinkListNoteBlock block,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return false; // a newer format: nothing here may change
        var result = _activeNoteEditor.DeleteLastLinkItemOrBlock(
            block, MaximumUndoOperationsPerNote);
        if (result is null) return false;

        if (result.BlockDeleted)
        {
            MarkNoteChanged(result.Note, scheduleSave: false);
            await SaveSnapshotAsync(cancellationToken);
            await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        }
        else
        {
            await SaveNowAsync(cancellationToken);
        }

        return true;
    }

    public void CopyLinkListBlock(LinkListNoteBlock block) =>
        _clipboardService.SetText(string.Join(Environment.NewLine, block.Items.Select(item => item.Url)));

    public async Task CutLinkListBlockAsync(LinkListNoteBlock block, CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        CopyLinkListBlock(block);
        await DeleteLinkListBlockAsync(block, cancellationToken);
    }

    public async Task DeleteLinkListBlockAsync(LinkListNoteBlock block, CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        var result = _activeNoteEditor.DeleteLinkListBlock(block, MaximumUndoOperationsPerNote);
        if (result is null) return;
        MarkNoteChanged(result.Note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
    }

    public async Task<TextNoteBlock?> CutTextBlockAsync(
        TextNoteBlock block,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        CopyTextBlock(block);
        return await DeleteTextBlockAsync(block, cancellationToken);
    }

    public async Task<TextNoteBlock?> DeleteTextBlockAsync(
        TextNoteBlock block,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        if (ActiveNote is not { } note) return null;
        var result = _activeNoteEditor.DeleteTextBlock(note, block, MaximumUndoOperationsPerNote);
        if (result is null) return null;
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        return result.FocusTarget;
    }

    public async Task<TextNoteBlock?> InsertTextBlockBeforeAsync(
        NoteBlock? anchor,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        if (ActiveNote is not { } note) return null;
        var result = _activeNoteEditor.InsertTextBlock(note, anchor, MaximumUndoOperationsPerNote);
        if (result is null) return null;

        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        return result.Block;
    }

    public void ResizeImage(ImageNoteBlock image, double requestedWidth, double availableWidth)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        _activeNoteEditor.ResizeImage(image, requestedWidth, availableWidth);
    }

    public async Task CommitImageResizeAsync(
        ImageNoteBlock image,
        double requestedWidth,
        double availableWidth,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is not { } note)
        {
            return;
        }

        var result = _activeNoteEditor.CommitImageResize(
            note, image, requestedWidth, availableWidth, MaximumUndoOperationsPerNote);
        if (result is null) return;
        await SaveNowAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
    }

    public TextNoteBlock EnsureFinalEditableTextBlock()
    {
        if (ActiveNote is not { } note)
        {
            throw new InvalidOperationException("No active note is available.");
        }

        if (note.Blocks.LastOrDefault() is TextNoteBlock finalText)
        {
            return finalText;
        }

        var block = note.Blocks.OfType<TextNoteBlock>().Any()
            ? new TextNoteBlock()
            : ActiveNoteEditor.CreateAutomaticTextBlock();
        note.Blocks.Add(block);
        return block;
    }

    public async Task NormalizeActiveTextBlocksAsync(
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is not { } note || !_activeNoteEditor.NormalizeActiveTextBlocks(note))
        {
            return;
        }

        MarkNoteChanged(note, scheduleSave: false);
        if (!note.IsTemporary)
        {
            await SaveSnapshotAsync(cancellationToken);
        }
    }

    public async Task<TextNoteBlock?> MergeEmptyTextBlockBackwardAsync(
        TextNoteBlock emptyBlock,
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return null; // a newer format: nothing here may change
        if (ActiveNote is not { } note) return null;
        var result = _activeNoteEditor.MergeEmptyTextBlockBackward(note, emptyBlock, MaximumUndoOperationsPerNote);
        if (result is null) return null;

        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        return result.FocusTarget;
    }

    public async Task UndoDocumentOperationAsync(
        CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is not { } note
            || !_activeNoteEditor.CanUndoDocumentOperation(note))
        {
            return;
        }

        CancelDebounce();
        var currentAssets = _activeNoteEditor.GetAssetNames(note).ToArray();
        if (!_activeNoteEditor.TryUndoDocumentOperation(
            note, image => image.AssetPath = _imageStore.GetAbsolutePath(image.AssetFileName)))
            return;
        OnPropertyChanged(nameof(ActiveBlocks));
        OnPropertyChanged(nameof(Content));
        SelectImage(null);
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(currentAssets, cancellationToken);
        OnPropertyChanged(nameof(CanUndoDocumentOperation));
    }

    public async Task RedoDocumentOperationAsync(CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is not { } note || !_activeNoteEditor.CanRedoDocumentOperation(note))
            return;

        CancelDebounce();
        var currentAssets = _activeNoteEditor.GetAssetNames(note).ToArray();
        if (!_activeNoteEditor.TryRedoDocumentOperation(
            note, image => image.AssetPath = _imageStore.GetAbsolutePath(image.AssetFileName)))
            return;
        OnPropertyChanged(nameof(ActiveBlocks));
        OnPropertyChanged(nameof(Content));
        SelectImage(null);
        MarkNoteChanged(note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(currentAssets, cancellationToken);
    }

    public async Task DeleteSelectedImageAsync(CancellationToken cancellationToken = default)
    {
        if (IsReadOnly) return; // a newer format: nothing here may change
        if (ActiveNote is null || SelectedImageBlock is not { } image)
        {
            return;
        }

        var result = _activeNoteEditor.DeleteImage(
            ActiveNote, image, MaximumUndoOperationsPerNote);
        if (result is null) return;
        MarkNoteChanged(ActiveNote, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(
            result.EvictedAssets.Append(result.AssetFileName),
            cancellationToken);
    }

    public async Task SaveNowAsync(CancellationToken cancellationToken = default)
    {
        CancelDebounce();
        if (ActiveNote is not { IsTemporary: false } note)
        {
            return;
        }

        UpdateAutomaticTitle(note);
        if (ShouldPersist(note))
        {
            EnsureSavedMembership(note);
        }

        await SaveSnapshotAsync(cancellationToken);
    }

    public async Task PrepareForExitAsync(CancellationToken cancellationToken = default)
    {
        Ai?.Shutdown(); // no AI request outlives the app
        await CloseReaderAsync(); // saves the reading position, releases the document
        var undoAssets = _activeNoteEditor.DiscardAllUndoHistory();
        if (ActiveNote is { IsTemporary: true } temporary)
        {
            var assets = _activeNoteEditor.GetAssetNames(temporary).Concat(undoAssets).ToArray();
            _activeNoteEditor.Unsubscribe(temporary);
            await DeleteUnreferencedAssetsAsync(assets, cancellationToken, temporary);
            return;
        }

        await SaveNowAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(undoAssets, cancellationToken);
    }

    public async Task LeaveAsync(CancellationToken cancellationToken = default)
    {
        IsMenuOpen = false;
        await ResolveCurrentForLeavingAsync(cancellationToken);

        if (ActiveNote is null || !ShouldPersist(ActiveNote))
        {
            var next = Notes.OrderByDescending(note => note.UpdatedAt).FirstOrDefault();
            if (next is null)
            {
                next = CreateNote(isTemporary: false);
                EnsureSavedMembership(next);
            }

            SetActive(next);
        }

        await SaveSnapshotAsync(cancellationToken);
    }

    private async Task<TextNoteBlock?> InsertManagedImageIntoTextAsync(
        TextNoteBlock target,
        int selectionStart,
        int selectionLength,
        ManagedNoteImage managed,
        double availableWidth,
        CancellationToken cancellationToken,
        string? title = null) =>
        (await CommitManagedImageAsync(
            ActiveNote,
            new NotesImageInsertionTarget.Text(target, selectionStart, selectionLength),
            managed,
            availableWidth,
            title,
            cancellationToken))?.FocusTarget;

    private async Task<TextNoteBlock?> InsertManagedImageAfterBlockAsync(
        NoteBlock target,
        ManagedNoteImage managed,
        double availableWidth,
        CancellationToken cancellationToken,
        string? title = null) =>
        (await CommitManagedImageAsync(
            ActiveNote,
            new NotesImageInsertionTarget.AfterBlock(target),
            managed,
            availableWidth,
            title,
            cancellationToken))?.FocusTarget;

    /// <summary>
    /// The one structural step for paste, drop, and capture: an already-written asset
    /// becomes an image block at <paramref name="target"/> as one undoable operation.
    /// The asset is deleted again when the note or target is no longer valid.
    /// </summary>
    private async Task<ImageInsertionResult?> CommitManagedImageAsync(
        NoteDocument? expectedNote,
        NotesImageInsertionTarget target,
        ManagedNoteImage managed,
        double availableWidth,
        string? title,
        CancellationToken cancellationToken)
    {
        if (expectedNote is null || !ReferenceEquals(ActiveNote, expectedNote))
        {
            await DeleteImportedAssetAsync(managed.AssetFileName, cancellationToken);
            return null;
        }

        var image = new ImageBlockData(
            managed.AssetFileName,
            managed.AbsolutePath,
            managed.NaturalWidth,
            managed.NaturalHeight,
            title);
        ImageInsertionResult? result;
        try
        {
            result = target switch
            {
                NotesImageInsertionTarget.Text text => _activeNoteEditor.InsertImageIntoText(
                    expectedNote, text.Block, text.SelectionStart, text.SelectionLength,
                    image, availableWidth, MaximumUndoOperationsPerNote),
                NotesImageInsertionTarget.AfterBlock after => _activeNoteEditor.InsertImageAfterBlock(
                    expectedNote, after.Block, image, availableWidth, MaximumUndoOperationsPerNote),
                NotesImageInsertionTarget.Boundary boundary => _activeNoteEditor.InsertImageBeforeBlock(
                    expectedNote, boundary.Before, image, availableWidth, MaximumUndoOperationsPerNote),
                _ => null
            };
        }
        catch
        {
            await DeleteImportedAssetAsync(managed.AssetFileName, CancellationToken.None);
            throw;
        }

        if (result is null)
        {
            await DeleteImportedAssetAsync(managed.AssetFileName, cancellationToken);
            return null;
        }

        MarkNoteChanged(result.Note, scheduleSave: false);
        await SaveSnapshotAsync(cancellationToken);
        await DeleteUnreferencedAssetsAsync(result.EvictedAssets, cancellationToken);
        return result;
    }

    private void SetActive(NoteDocument note)
    {
        CancelDebounce();
        var previous = ActiveNote;
        // An open formula editor never leaves its draft behind: its structural change
        // is applied (synchronously, before the switch) and saved in the background.
        if (previous is not null && !ReferenceEquals(previous, note))
        {
            foreach (var editing in previous.Blocks.OfType<FormulaNoteBlock>().Where(block => block.IsEditing).ToList())
                _ = CommitFormulaEditAsync(editing);
        }

        if (previous is not null)
        {
            previous.IsActive = false;
        }

        RememberOpened(previous, note);
        _activeNoteEditor.Subscribe(note);
        ActiveNote = note;
        note.IsActive = true;
        SelectImage(null);
        OnPropertyChanged(nameof(ActiveBlocks));
        OnPropertyChanged(nameof(Content));
        OnPropertyChanged(nameof(ActiveTitle));
        OnPropertyChanged(nameof(IsTemporary));
        OnPropertyChanged(nameof(FilteredNotes));
        OnPropertyChanged(nameof(CanUndoDocumentOperation));
        OnPropertyChanged(nameof(CanRedoDocumentOperation));
        _navigationOrder ??= [.. FilteredNotes];
        OnPropertyChanged(nameof(CanGoToPreviousNote));
        OnPropertyChanged(nameof(CanGoToNextNote));
        RefreshActiveDates();

        if (previous is not null
            && !ReferenceEquals(previous, note)
            && !Notes.Contains(previous))
        {
            _activeNoteEditor.Unsubscribe(previous);
        }
    }

    private Task ResolveCurrentForLeavingAsync(CancellationToken cancellationToken = default)
    {
        CancelDebounce();
        return ActiveNote is { } active ? ResolveForLeavingAsync(active, cancellationToken) : Task.CompletedTask;
    }

    private async Task ResolveForLeavingAsync(NoteDocument leaving, CancellationToken cancellationToken = default)
    {
        CancelDebounce();
        if (leaving.IsTemporary)
        {
            var temporary = leaving;
            var assets = _activeNoteEditor.GetAssetNames(temporary)
                .Concat(_activeNoteEditor.DiscardUndoHistory(temporary.Id))
                .ToArray();
            _activeNoteEditor.Unsubscribe(temporary);
            await DeleteUnreferencedAssetsAsync(assets, cancellationToken, temporary);
            return;
        }

        UpdateAutomaticTitle(leaving);
        if (ShouldPersist(leaving))
        {
            EnsureSavedMembership(leaving);
        }
        else
        {
            RemoveFromSavedNotes(leaving);
        }

        await SaveSnapshotAsync(cancellationToken);
    }

    private void MarkNoteChanged(NoteDocument note, bool scheduleSave = true)
    {
        note.UpdatedAt = _now();
        if (ReferenceEquals(note, ActiveNote)) RefreshActiveDates();
        UpdateAutomaticTitle(note);
        if (!note.IsTemporary && ShouldPersist(note))
        {
            EnsureSavedMembership(note);
        }

        if (ReferenceEquals(note, ActiveNote))
        {
            OnPropertyChanged(nameof(Content));
            OnPropertyChanged(nameof(ActiveTitle));
            OnPropertyChanged(nameof(ActiveBlocks));
        }

        OnPropertyChanged(nameof(FilteredNotes));
        if (scheduleSave && !note.IsTemporary)
        {
            ScheduleSave();
        }
    }

    private void ScheduleSave()
    {
        _ = _activeNoteEditor.ScheduleDebouncedSave(SaveScheduledSnapshotAsync);
    }

    private async Task SaveScheduledSnapshotAsync(CancellationToken cancellationToken)
    {
        if (ActiveNote is { IsTemporary: false } note)
        {
            UpdateAutomaticTitle(note);
            if (ShouldPersist(note))
            {
                EnsureSavedMembership(note);
            }

            await SaveSnapshotAsync(cancellationToken);
        }
    }

    private async Task SaveSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (HasLoadFailure || IsReadOnly)
        {
            return;
        }

        var persistedNotes = Notes.Where(ShouldPersist).ToList();
        var state = new NotesStorageState
        {
            Notes = persistedNotes,
            LastOpenedNoteId = ActiveNote is { } note && ShouldPersist(note)
                ? note.Id
                : null,
            ExtensionData = _rootExtensionData
        };
        await _store.SaveAsync(state, cancellationToken);
    }

    private void UpdateAutomaticTitle(NoteDocument note)
    {
        note.Title = NoteTitlePolicy.ResolveTitle(note);
        if (note.HasManualTitle) return;
        note.IsTitleLocked = false;
        if (ReferenceEquals(note, ActiveNote))
        {
            OnPropertyChanged(nameof(ActiveTitle));
        }

        OnPropertyChanged(nameof(FilteredNotes));
    }

    private void EnsureSavedMembership(NoteDocument note)
    {
        _collection.EnsureSavedMembership(note);
    }

    private void RemoveFromSavedNotes(NoteDocument note)
    {
        _collection.RemoveFromSavedNotes(note);
    }

    private NoteDocument CreateNote(bool isTemporary) => _collection.CreateNote(isTemporary);

    private void InitializeImagePaths(NoteDocument note)
    {
        // N9: a document's copy is found (or found missing) when its note loads; nothing opens.
        foreach (var document in note.Blocks.OfType<DocumentNoteBlock>()) InitializeDocument(document);
        foreach (var image in note.Blocks.OfType<ImageNoteBlock>())
        {
            image.AssetPath = _imageStore.GetAbsolutePath(image.AssetFileName);
            if (!double.IsFinite(image.DisplayWidth) || image.DisplayWidth <= 0)
            {
                image.DisplayWidth = image.NaturalWidth > 0
                    ? image.NaturalWidth
                    : 240;
            }
        }
    }

    private static string GetTextContent(NoteDocument note) =>
        string.Join(
            Environment.NewLine,
            note.Blocks.OfType<TextNoteBlock>().Select(block => block.Text));

    private static bool IsMeaningful(NoteDocument note) =>
        note.HasManualTitle
        || note.Blocks.OfType<TextNoteBlock>().Any(block =>
            !string.IsNullOrWhiteSpace(block.Text))
        || note.Blocks.OfType<ImageNoteBlock>().Any()
        || note.Blocks.OfType<LinkListNoteBlock>().Any(block => block.Items.Count > 0)
        || note.Blocks.OfType<FormulaNoteBlock>().Any(block => !string.IsNullOrWhiteSpace(block.Source))
        || note.Blocks.OfType<DocumentNoteBlock>().Any()
        || note.Blocks.OfType<TableNoteBlock>().Any()
        || NotesCompatibility.HasPreservedContent(note);

    private HashSet<string> GetReferencedAssetNames(NoteDocument? excludedNote = null) =>
        Notes.Where(note => !ReferenceEquals(note, excludedNote))
            .SelectMany(_activeNoteEditor.GetAssetNames)
            .Concat(ActiveNote is not null && !ReferenceEquals(ActiveNote, excludedNote)
                ? _activeNoteEditor.GetAssetNames(ActiveNote)
                : [])
            .Concat(_activeNoteEditor.GetReferencedUndoAssetNames())
            // A deleted note kept for Undo still needs its files.
            .Concat(RetainedDeletedAssetNames())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task DeleteUnreferencedAssetsAsync(
        IEnumerable<string> candidates,
        CancellationToken cancellationToken = default,
        NoteDocument? excludedNote = null)
    {
        var referenced = GetReferencedAssetNames(excludedNote);
        List<System.Text.Json.JsonElement>? preserved = null;
        foreach (var asset in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (referenced.Contains(asset)) continue;
            // Data a newer build wrote may use this file in a way this build cannot see:
            // keep any asset it mentions. A kept file is only disk space; a deleted one is lost.
            preserved ??= PreservedJson().ToList();
            if (NotesCompatibility.MayReferenceAsset(preserved, asset)) continue;
            await DeleteImportedAssetAsync(asset, cancellationToken);
            // A document copy that is gone takes its remembered reading position with it.
            if (asset.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                await _readerState.ForgetAssetAsync(asset, cancellationToken);
        }
    }

    // Everything kept without being understood: root, notes, blocks, links, and the same
    // in undo history (a restored block brings its data back).
    private IEnumerable<System.Text.Json.JsonElement> PreservedJson()
    {
        var notes = Notes.Append(ActiveNote).Concat(_retainedDeletedNotes).OfType<NoteDocument>().Distinct();
        return NotesCompatibility.Values(_rootExtensionData)
            .Concat(notes.SelectMany(note =>
                NotesCompatibility.Values(note.ExtensionData).Concat(NotesCompatibility.PreservedJson(note.Blocks))))
            .Concat(NotesCompatibility.PreservedJson(_activeNoteEditor.GetUndoSnapshotBlocks()));
    }

    private async Task DeleteImportedAssetAsync(
        string asset,
        CancellationToken cancellationToken)
    {
        await Task.Run(
            () => _imageStore.DeleteAsync(asset, cancellationToken),
            cancellationToken);
    }

    private void OnTrackedNoteChanged(object? sender, NotePropertyChangedEventArgs e)
    {
        if (ReferenceEquals(e.Note, ActiveNote) && e.Change.PropertyName == nameof(NoteDocument.Title))
        {
            OnPropertyChanged(nameof(ActiveTitle));
        }

        // The rows show these themselves; rebuilding the list for them would replace the row
        // whose rename box is about to take the keyboard (a rename from the ⋯ menu), or the row
        // just selected (with its focus) while selecting notes.
        if (e.Change.PropertyName is nameof(NoteDocument.IsRenaming) or nameof(NoteDocument.IsActive)
            or nameof(NoteDocument.IsSelected)) return;
        OnPropertyChanged(nameof(FilteredNotes));
    }

    private void CancelDebounce()
    {
        _activeNoteEditor.CancelPendingSave();
    }

}
