using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Pdf;

namespace FloatingTools.App.ViewModels;

public enum PdfReaderStatus
{
    Loading,
    Ready,
    Failed
}

/// <summary>
/// One Notes document open in the internal reader (N11–N13): loading and error states, the
/// zoom (fit width or a chosen percentage), the page indicator, search, and the remembered
/// reading position. The PDF itself is an <see cref="IPdfDocumentSession"/>; nothing here
/// touches native resources.
/// </summary>
public sealed partial class NotePdfReaderViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>How long the reading position waits after the last scroll before it is saved.</summary>
    public static TimeSpan PositionSaveDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long typing pauses before a search starts.</summary>
    public static TimeSpan SearchDelay { get; set; } = TimeSpan.FromMilliseconds(220);

    private readonly INotePdfEngine _engine;
    private readonly INotesReaderStateStore _state;
    private readonly IClipboardService _clipboard;
    private readonly Func<DocumentNoteBlock, Task> _openExternally;
    private readonly Func<Task> _back;
    private readonly string _assetPath;
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _searching;
    private CancellationTokenSource? _positionSave;
    private PdfTextSearch? _search;
    private PdfReadingPosition _position = PdfReadingPosition.Start;
    private bool _positionDirty;
    private double _viewportWidth;
    private bool _closed;

    public NotePdfReaderViewModel(DocumentNoteBlock document, string assetPath, INotePdfEngine engine,
        INotesReaderStateStore state, IClipboardService clipboard, Func<DocumentNoteBlock, Task> openExternally, Func<Task>? back = null)
    {
        Document = document;
        _assetPath = assetPath;
        _engine = engine;
        _state = state;
        _clipboard = clipboard;
        _openExternally = openExternally;
        _back = back ?? (() => Task.CompletedTask);
    }

    public DocumentNoteBlock Document { get; }

    public string Title => Document.DisplayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading), nameof(IsReady), nameof(IsFailed))]
    private PdfReaderStatus _status = PdfReaderStatus.Loading;

    public bool IsLoading => Status == PdfReaderStatus.Loading;
    public bool IsReady => Status == PdfReaderStatus.Ready;
    public bool IsFailed => Status == PdfReaderStatus.Failed;

    [ObservableProperty]
    private string _failureTitle = string.Empty;

    [ObservableProperty]
    private string _failureDetail = string.Empty;

    public PdfOpenError? FailureKind { get; private set; }

    /// <summary>The open document, once <see cref="IsReady"/>.</summary>
    public IPdfDocumentSession? Session { get; private set; }

    /// <summary>Where to start reading: the remembered position, or the first page.</summary>
    public PdfReadingPosition InitialPosition { get; private set; } = PdfReadingPosition.Start;

    public int PageCount => Session?.PageCount ?? 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageIndicator))]
    private int _currentPageNumber = 1;

    public string PageIndicator => PageCount == 0 ? string.Empty : $"{CurrentPageNumber} / {PageCount}";

    // ------------------------------------------------------------------ open and close

    public async Task LoadAsync()
    {
        _loading = new CancellationTokenSource();
        try
        {
            var remembered = await _state.GetAsync(Document.Id, Document.AssetFileName, _loading.Token);
            var session = await _engine.OpenAsync(_assetPath, _loading.Token);
            if (_closed)
            {
                await session.DisposeAsync();
                return;
            }

            Session = session;
            _search = new PdfTextSearch(session);
            if (remembered is { } position)
            {
                InitialPosition = position with { PageIndex = Math.Clamp(position.PageIndex, 0, session.PageCount - 1) };
                _position = InitialPosition;
                if (position.Zoom is { } zoom)
                {
                    IsFitWidth = false;
                    _zoom = PdfReaderZoom.Clamp(zoom);
                }
            }

            CurrentPageNumber = InitialPosition.PageIndex + 1;
            if (IsFitWidth) _zoom = PdfReaderLayout.FitWidthZoom(session.Pages, _viewportWidth);
            OnPropertyChanged(nameof(Session));
            OnPropertyChanged(nameof(PageCount));
            OnPropertyChanged(nameof(PageIndicator));
            OnPropertyChanged(nameof(Zoom));
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(IsFitWidth));
            Status = PdfReaderStatus.Ready;
        }
        catch (OperationCanceledException)
        {
        }
        catch (PdfOpenException exception)
        {
            Fail(exception.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            Fail(PdfOpenError.Unreadable);
        }
    }

    private void Fail(PdfOpenError error)
    {
        FailureKind = error;
        (FailureTitle, FailureDetail) = error switch
        {
            PdfOpenError.Missing => ("Document unavailable", "Its copy in Notes was not found."),
            PdfOpenError.PasswordRequired => ("This PDF is password-protected", "Open it externally to enter the password."),
            PdfOpenError.Damaged => ("This PDF can't be read", "The file is damaged or is not a PDF."),
            PdfOpenError.Unsupported => ("This PDF can't be read here", "It uses a format or protection the reader doesn't support."),
            PdfOpenError.EngineUnavailable => ("The PDF reader isn't available", "Open the document externally instead."),
            _ => ("This PDF can't be opened", "The file could not be read.")
        };
        OnPropertyChanged(nameof(CanOpenExternally));
        Status = PdfReaderStatus.Failed;
    }

    public bool CanOpenExternally => FailureKind != PdfOpenError.Missing;

    [RelayCommand]
    private Task OpenExternallyAsync() => _openExternally(Document);

    /// <summary>Back to the note (the note view closes this reader).</summary>
    [RelayCommand]
    private Task BackAsync() => _back();

    /// <summary>Saves the reading position and closes the document. Safe to call twice.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        _loading?.Cancel();
        _searching?.Cancel();
        _positionSave?.Cancel();
        await SavePositionAsync();
        if (Session is { } session) await session.DisposeAsync();
    }

    // ------------------------------------------------------------------ zoom

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    private bool _isFitWidth = true;

    private double _zoom = 1;

    /// <summary>The effective zoom (1.0 = 100 %, actual size). The view anchors the content when it changes.</summary>
    public double Zoom
    {
        get => _zoom;
        private set
        {
            var clamped = PdfReaderZoom.Clamp(value);
            if (Math.Abs(clamped - _zoom) < 0.0001) return;
            OnPropertyChanging(nameof(Zoom));
            _zoom = clamped;
            OnPropertyChanged(nameof(Zoom));
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(CanZoomIn));
            OnPropertyChanged(nameof(CanZoomOut));
        }
    }

    public string ZoomText => $"{PdfReaderZoom.Percent(Zoom)}%";
    public bool CanZoomIn => Zoom < PdfReaderZoom.Max - 0.001;
    public bool CanZoomOut => Zoom > PdfReaderZoom.Min + 0.001;

    /// <summary>The reader's viewport width changed (panel resize, dock change): fit width follows it; a chosen zoom stays.</summary>
    public void SetViewportWidth(double width)
    {
        _viewportWidth = width;
        if (IsFitWidth && Session is { } session) Zoom = PdfReaderLayout.FitWidthZoom(session.Pages, width);
    }

    [RelayCommand]
    public void ZoomIn() => SetManualZoom(PdfReaderZoom.StepIn(Zoom));

    [RelayCommand]
    public void ZoomOut() => SetManualZoom(PdfReaderZoom.StepOut(Zoom));

    [RelayCommand]
    public void ActualSize() => SetManualZoom(1);

    /// <summary>A chosen zoom (the zoom menu's sizes).</summary>
    public void SetZoom(double zoom) => SetManualZoom(PdfReaderZoom.Clamp(zoom));

    [RelayCommand]
    public void FitWidth()
    {
        IsFitWidth = true;
        if (Session is { } session) Zoom = PdfReaderLayout.FitWidthZoom(session.Pages, _viewportWidth);
        MarkPositionDirty();
    }

    /// <summary>Ctrl+wheel and pinch (which Windows sends as Ctrl+wheel, ±120 a notch): one step per notch.</summary>
    public void ZoomByWheel(int delta)
    {
        if (delta == 0) return;
        var steps = Math.Max(1, Math.Abs(delta) / 120);
        var zoom = Zoom;
        for (var step = 0; step < steps; step++) zoom = delta > 0 ? PdfReaderZoom.StepIn(zoom) : PdfReaderZoom.StepOut(zoom);
        SetManualZoom(zoom);
    }

    private void SetManualZoom(double zoom)
    {
        IsFitWidth = false;
        Zoom = zoom;
        OnPropertyChanged(nameof(ZoomText));
        MarkPositionDirty();
    }

    // ------------------------------------------------------------------ reading position

    /// <summary>The view reports the page at the top of the reader and how far down it is.</summary>
    public void ReportPosition(int pageIndex, double pageOffset, int? shownPageIndex = null)
    {
        if (Session is null || pageIndex < 0) return;
        CurrentPageNumber = Math.Clamp((shownPageIndex ?? pageIndex) + 1, 1, PageCount);
        var position = new PdfReadingPosition(pageIndex, Math.Clamp(pageOffset, 0, 1), null);
        if (position.PageIndex == _position.PageIndex && Math.Abs(position.PageOffset - _position.PageOffset) < 0.01) return;
        _position = position;
        MarkPositionDirty();
    }

    private void MarkPositionDirty()
    {
        if (Session is null || _closed) return;
        _positionDirty = true;
        _positionSave?.Cancel();
        _positionSave = new CancellationTokenSource();
        _ = SaveLaterAsync(_positionSave.Token);
    }

    private async Task SaveLaterAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(PositionSaveDelay, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await SavePositionAsync();
    }

    /// <summary>Writes the position now (the reader closing, the app exiting).</summary>
    public async Task SavePositionAsync()
    {
        if (!_positionDirty || Session is null) return;
        _positionDirty = false;
        var position = _position with { Zoom = IsFitWidth ? null : Zoom };
        try
        {
            await _state.SetAsync(Document.Id, Document.AssetFileName, position);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // A position is a convenience; reading goes on.
        }
    }

    // ------------------------------------------------------------------ search

    [ObservableProperty]
    private bool _isSearchOpen;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _searchStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMatches))]
    private IReadOnlyList<PdfSearchMatch> _matches = [];

    /// <summary>The match to show: the view scrolls to it and highlights it.</summary>
    [ObservableProperty]
    private PdfSearchMatch? _currentMatch;

    [ObservableProperty]
    private bool _isSearching;

    public bool HasMatches => Matches.Count > 0;

    /// <summary>Raised when the search box should take the keyboard (Ctrl+F).</summary>
    public event EventHandler? SearchFocusRequested;

    [RelayCommand]
    public void OpenSearch()
    {
        if (!IsReady) return;
        IsSearchOpen = true;
        SearchFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        _searching?.Cancel();
        SearchQuery = string.Empty;
    }

    partial void OnSearchQueryChanged(string value) => _ = SearchAsync(value);

    /// <summary>The running (or last) search, for tests and the view.</summary>
    public Task? SearchTask { get; private set; }

    private Task SearchAsync(string query)
    {
        _searching?.Cancel();
        var cancel = _searching = new CancellationTokenSource();
        return SearchTask = RunSearchAsync(query, cancel.Token);
    }

    private async Task RunSearchAsync(string query, CancellationToken token)
    {
        Matches = [];
        CurrentMatch = null;
        if (_search is null || string.IsNullOrWhiteSpace(query))
        {
            IsSearching = false;
            SearchStatus = string.Empty;
            return;
        }

        try
        {
            await Task.Delay(SearchDelay, token);
            IsSearching = true;
            SearchStatus = "Searching…";
            var start = Math.Max(0, CurrentPageNumber - 1);
            var found = 0;
            // The first match at or after the current page is shown as soon as it is found.
            var progress = new SynchronousProgress<PdfSearchProgress>(step =>
            {
                if (token.IsCancellationRequested) return;
                found += step.Matches.Count;
                if (CurrentMatch is null && step.Matches.Count > 0) CurrentMatch = step.Matches[0];
                SearchStatus = found == 0 ? "Searching…" : $"Searching… {found}";
            });
            var all = await _search.FindAllAsync(query, progress, token, start);
            token.ThrowIfCancellationRequested();
            Matches = all;
            IsSearching = false;
            if (all.Count == 0)
            {
                SearchStatus = "No results";
                CurrentMatch = null;
                return;
            }

            CurrentMatch ??= all[0];
            UpdateSearchStatus();
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer query (or closed).
        }
        catch (ObjectDisposedException)
        {
        }
    }

    [RelayCommand]
    public void FindNext() => Step(+1);

    [RelayCommand]
    public void FindPrevious() => Step(-1);

    private void Step(int direction)
    {
        if (Matches.Count == 0) return;
        var index = CurrentMatch is { } current ? IndexOf(current) : -1;
        index = index < 0 ? (direction > 0 ? 0 : Matches.Count - 1) : (index + direction + Matches.Count) % Matches.Count;
        CurrentMatch = Matches[index];
        UpdateSearchStatus();
    }

    private int IndexOf(PdfSearchMatch match)
    {
        for (var index = 0; index < Matches.Count; index++)
            if (Matches[index] == match) return index;
        return -1;
    }

    private void UpdateSearchStatus()
    {
        var index = CurrentMatch is { } current ? IndexOf(current) : -1;
        SearchStatus = Matches.Count == 0 ? "No results" : $"{index + 1} of {Matches.Count}";
    }

    // ------------------------------------------------------------------ copy

    /// <summary>Copies plain text taken from the PDF's text (never from PDF actions) to the clipboard.</summary>
    public bool CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        _clipboard.SetText(text);
        return true;
    }

    // Reports on the UI thread, in order (posted, so a caller waiting on the UI thread never deadlocks).
    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public void Report(T value)
        {
            if (_context is null || SynchronizationContext.Current == _context) report(value);
            else _context.Post(static state => ((Action)state!)(), (Action)(() => report(value)));
        }
    }
}
