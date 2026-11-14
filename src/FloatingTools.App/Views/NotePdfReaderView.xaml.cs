using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Controls;
using FloatingTools.App.Notes.PdfReader;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// The internal PDF reader page of Notes (N11–N13): a compact header, search, and the
/// continuous page column. This code-behind connects the scroll viewport to the page surface
/// (which pages to render), keeps the content under the pointer (or the viewport's centre)
/// in place when zooming, restores and reports the reading position, and owns the reader's
/// keyboard while focus is inside it — Ctrl+F, Esc, Ctrl+C and the zoom keys never reach the
/// panel's own shortcuts from here, and nothing here acts when focus is elsewhere.
/// </summary>
public partial class NotePdfReaderView : UserControl
{
    public static readonly DependencyProperty ChromeFlowDirectionProperty =
        DependencyProperty.Register(nameof(ChromeFlowDirection), typeof(FlowDirection), typeof(NotePdfReaderView),
            new PropertyMetadata(FlowDirection.LeftToRight));

    /// <summary>The interface direction for the header and search bar (pages always read left to right).</summary>
    public FlowDirection ChromeFlowDirection
    {
        get => (FlowDirection)GetValue(ChromeFlowDirectionProperty);
        set => SetValue(ChromeFlowDirectionProperty, value);
    }

    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(140);

    private readonly DispatcherTimer _settle;
    private NotePdfReaderViewModel? _viewModel;
    private ZoomAnchor? _anchor;
    private Point? _pointerAnchor;
    private bool _positionRestored;
    private bool _restoring;

    public NotePdfReaderView()
    {
        InitializeComponent();
        _settle = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = SettleDelay };
        _settle.Tick += (_, _) =>
        {
            _settle.Stop();
            UpdateViewport(settled: true);
        };
        DataContextChanged += (_, _) => Attach(DataContext as NotePdfReaderViewModel);
        Unloaded += (_, _) => _settle.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _viewModel?.IsReady == true) FocusPages();
        };
    }

    /// <summary>The modifier keys held now (tests substitute this; synthetic events cannot hold Ctrl).</summary>
    internal Func<ModifierKeys> ModifierKeysProvider { get; set; } = () => Keyboard.Modifiers;

    /// <summary>Where the pointer is over the pages viewport (tests substitute this; synthetic events have no position).</summary>
    internal Func<MouseEventArgs, Point>? PointerPositionProvider { get; set; }

    internal NotePdfReaderViewModel? ViewModel => _viewModel;
    internal ScrollViewer Scroller => ReaderScrollViewer;
    internal Controls.PdfReader.PdfPagesSurface Pages => ReaderPages;

    private void Attach(NotePdfReaderViewModel? viewModel)
    {
        if (ReferenceEquals(viewModel, _viewModel)) return;
        if (_viewModel is { } old)
        {
            old.PropertyChanging -= ViewModel_OnPropertyChanging;
            old.PropertyChanged -= ViewModel_OnPropertyChanged;
            old.SearchFocusRequested -= ViewModel_OnSearchFocusRequested;
        }

        _viewModel = viewModel;
        _positionRestored = false;
        _anchor = null;
        ReaderPages.SetSession(null);
        if (viewModel is null) return;
        viewModel.PropertyChanging += ViewModel_OnPropertyChanging;
        viewModel.PropertyChanged += ViewModel_OnPropertyChanged;
        viewModel.SearchFocusRequested += ViewModel_OnSearchFocusRequested;
        if (viewModel.IsReady) ShowDocument();
    }

    private void ShowDocument()
    {
        if (_viewModel?.Session is not { } session) return;
        ReaderPages.SetZoom(_viewModel.Zoom);
        ReaderPages.SetViewportWidth(ReaderScrollViewer.ViewportWidth);
        ReaderPages.SetSession(session);
        _viewModel.SetViewportWidth(ReaderScrollViewer.ViewportWidth);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RestorePosition);
        if (IsVisible) FocusPages();
    }

    /// <summary>Gives the pages the keyboard (unless the search box has it, or <paramref name="fromSearch"/>: it is closing).</summary>
    internal void FocusPages(bool fromSearch = false)
    {
        if (ReaderPages.IsKeyboardFocusWithin || !fromSearch && ReaderSearchTextBox.IsKeyboardFocusWithin) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ReaderPages.Focus());
    }

    // ------------------------------------------------------------------ view model

    private void ViewModel_OnPropertyChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName == nameof(NotePdfReaderViewModel.Zoom)) _anchor = CaptureAnchor();
    }

    private void ViewModel_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null) return;
        switch (e.PropertyName)
        {
            case nameof(NotePdfReaderViewModel.Status):
                if (_viewModel.IsReady) ShowDocument();
                break;
            case nameof(NotePdfReaderViewModel.Zoom):
                ApplyZoom();
                break;
            case nameof(NotePdfReaderViewModel.Matches):
            case nameof(NotePdfReaderViewModel.CurrentMatch):
                ReaderPages.SetMatches(_viewModel.Matches, _viewModel.CurrentMatch);
                if (e.PropertyName == nameof(NotePdfReaderViewModel.CurrentMatch)) _ = RevealCurrentMatchAsync();
                break;
            case nameof(NotePdfReaderViewModel.IsSearchOpen):
                if (!_viewModel.IsSearchOpen) FocusPages(fromSearch: true);
                break;
        }
    }

    private void ViewModel_OnSearchFocusRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            ReaderSearchTextBox.Focus();
            ReaderSearchTextBox.SelectAll();
        });

    // ------------------------------------------------------------------ viewport

    private void ReaderScrollViewer_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyViewportWidth();
    }

    // Fit width follows the reader's width (panel size, dock); a chosen zoom stays.
    private void ApplyViewportWidth()
    {
        if (_viewModel is null) return;
        _pointerAnchor = null;
        ReaderPages.SetViewportWidth(ReaderScrollViewer.ViewportWidth);
        _viewModel.SetViewportWidth(ReaderScrollViewer.ViewportWidth);
    }

    private void ReaderScrollViewer_OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // The viewport width is final here (in SizeChanged it can still be the old one).
        if (e.ViewportWidthChange != 0) ApplyViewportWidth();
        UpdateViewport(settled: false);
        _settle.Stop();
        _settle.Start();
        if (!_restoring) ReportPosition();
    }

    private void UpdateViewport(bool settled) =>
        ReaderPages.SetViewport(new Rect(ReaderScrollViewer.HorizontalOffset, ReaderScrollViewer.VerticalOffset,
            Math.Max(0, ReaderScrollViewer.ViewportWidth), Math.Max(0, ReaderScrollViewer.ViewportHeight)), settled);

    private void ReportPosition()
    {
        if (_viewModel is null || ReaderPages.Layout is not { PageCount: > 0 } layout || !_positionRestored) return;
        var top = ReaderScrollViewer.VerticalOffset;
        var page = layout.PageAt(top);
        var rect = layout.PageRect(page);
        if (top > rect.Bottom && page + 1 < layout.PageCount) rect = layout.PageRect(++page);
        var offset = rect.Height > 0 ? Math.Clamp((top - rect.Y) / rect.Height, 0, 1) : 0;
        var shown = layout.PageAt(top + ReaderScrollViewer.ViewportHeight / 2);
        _viewModel.ReportPosition(page, offset, shown);
    }

    private void RestorePosition()
    {
        if (_viewModel is null || ReaderPages.Layout is not { PageCount: > 0 } layout || _positionRestored) return;
        UpdateLayout();
        var position = _viewModel.InitialPosition;
        var page = Math.Clamp(position.PageIndex, 0, layout.PageCount - 1);
        var rect = layout.PageRect(page);
        _restoring = true;
        try
        {
            var y = page == 0 && position.PageOffset <= 0 ? 0 : rect.Y + position.PageOffset * rect.Height;
            ReaderScrollViewer.ScrollToVerticalOffset(y);
            ReaderScrollViewer.ScrollToHorizontalOffset(Math.Max(0, (layout.ExtentWidth - ReaderScrollViewer.ViewportWidth) / 2));
            ReaderScrollViewer.UpdateLayout();
        }
        finally
        {
            _restoring = false;
        }

        _positionRestored = true;
        UpdateViewport(settled: false);
        _settle.Start();
        ReportPosition();
    }

    // ------------------------------------------------------------------ zoom

    /// <summary>The document point that should stay put through a zoom, and where it is in the viewport.</summary>
    private sealed record ZoomAnchor(int Page, Point Fraction, Point InViewport);

    private ZoomAnchor? CaptureAnchor()
    {
        if (ReaderPages.Layout is not { PageCount: > 0 } layout) return null;
        // The pointer (Ctrl+wheel, pinch) or the viewport's centre (buttons, keys, menu); for a
        // width change in fit mode, the top of the viewport (so reading continues from there).
        var inViewport = _pointerAnchor ?? new Point(ReaderScrollViewer.ViewportWidth / 2,
            _viewModel?.IsFitWidth == true ? 0 : ReaderScrollViewer.ViewportHeight / 2);
        _pointerAnchor = null;
        var column = new Point(ReaderScrollViewer.HorizontalOffset + inViewport.X, ReaderScrollViewer.VerticalOffset + inViewport.Y);
        var (page, fraction) = layout.ToPage(column);
        return page < 0 ? null : new ZoomAnchor(page, fraction, inViewport);
    }

    private void ApplyZoom()
    {
        if (_viewModel is null) return;
        SmoothWheelScrollBehavior.Cancel(ReaderScrollViewer);
        var anchor = _anchor;
        _anchor = null;
        ReaderPages.SetZoom(_viewModel.Zoom);
        if (ReaderPages.Layout is not { } layout || anchor is null || !_positionRestored) return;
        ReaderScrollViewer.UpdateLayout();
        var column = layout.ToColumn(anchor.Page, anchor.Fraction);
        _restoring = true;
        try
        {
            ReaderScrollViewer.ScrollToHorizontalOffset(Math.Max(0, column.X - anchor.InViewport.X));
            ReaderScrollViewer.ScrollToVerticalOffset(Math.Max(0, column.Y - anchor.InViewport.Y));
            ReaderScrollViewer.UpdateLayout();
        }
        finally
        {
            _restoring = false;
        }

        UpdateViewport(settled: false);
        _settle.Stop();
        _settle.Start();
        ReportPosition();
    }

    /// <summary>
    /// Ctrl+wheel zooms at the pointer and does not scroll. A touchpad pinch arrives the same
    /// way (Windows sends Ctrl+WM_MOUSEWHEEL, ±120 per step — the N3 finding). Without Ctrl the
    /// wheel scrolls (smoothly, as everywhere in the panel).
    /// </summary>
    private void ReaderScrollViewer_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ModifierKeysProvider() != ModifierKeys.Control || _viewModel is not { IsReady: true } viewModel) return;
        e.Handled = true;
        _pointerAnchor = PointerPositionProvider?.Invoke(e) ?? e.GetPosition(ReaderScrollViewer);
        viewModel.ZoomByWheel(e.Delta);
        _pointerAnchor = null;
    }

    private void ZoomButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (ReaderZoomButton.ContextMenu is not { } menu || _viewModel is null) return;
        ReaderFitWidthMenuItem.IsChecked = _viewModel.IsFitWidth;
        foreach (var item in menu.Items.OfType<MenuItem>())
            if (item.Tag is string tag) item.IsChecked = !_viewModel.IsFitWidth && Math.Abs(double.Parse(tag, CultureInfo.InvariantCulture) - _viewModel.Zoom) < 0.001;
        menu.PlacementTarget = ReaderZoomButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void FitWidthMenuItem_OnClick(object sender, RoutedEventArgs e) => _viewModel?.FitWidth();

    private void ZoomMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom))
            _viewModel?.SetZoom(zoom);
    }

    // ------------------------------------------------------------------ search

    private async Task RevealCurrentMatchAsync()
    {
        if (_viewModel?.CurrentMatch is not { } match || ReaderPages.Layout is not { } layout) return;
        // The page first (immediately), then the exact place once PDFium has its rectangles.
        var page = layout.PageRect(match.PageIndex);
        if (page.Bottom < ReaderScrollViewer.VerticalOffset || page.Top > ReaderScrollViewer.VerticalOffset + ReaderScrollViewer.ViewportHeight)
            ScrollTo(new Rect(page.X, page.Y, page.Width, Math.Min(page.Height, 1)));
        if (await ReaderPages.CurrentMatchColumnBoundsAsync() is { } bounds && _viewModel?.CurrentMatch == match) ScrollTo(bounds);
    }

    private void ScrollTo(Rect target)
    {
        SmoothWheelScrollBehavior.Cancel(ReaderScrollViewer);
        var top = ReaderScrollViewer.VerticalOffset;
        var height = ReaderScrollViewer.ViewportHeight;
        if (target.Top < top + 24 || target.Bottom > top + height - 24)
            ReaderScrollViewer.ScrollToVerticalOffset(Math.Max(0, target.Top - height / 3));
        var left = ReaderScrollViewer.HorizontalOffset;
        var width = ReaderScrollViewer.ViewportWidth;
        if (target.Left < left || target.Right > left + width)
            ReaderScrollViewer.ScrollToHorizontalOffset(Math.Max(0, target.Left - 24));
    }

    private void SearchTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;
        if (e.Key == Key.Enter)
        {
            if (ModifierKeysProvider() == ModifierKeys.Shift) _viewModel.FindPrevious();
            else _viewModel.FindNext();
            e.Handled = true;
        }
    }

    private void CloseSearchButton_OnClick(object sender, RoutedEventArgs e) => _viewModel?.CloseSearch();

    private void SearchMenuItem_OnClick(object sender, RoutedEventArgs e) => _viewModel?.OpenSearch();

    // ------------------------------------------------------------------ copy

    private void PagesMenu_OnOpened(object sender, RoutedEventArgs e) => ReaderCopyMenuItem.IsEnabled = ReaderPages.Selection.HasSelection;

    private async void CopyMenuItem_OnClick(object sender, RoutedEventArgs e) => await CopySelectionAsync();

    internal async Task<bool> CopySelectionAsync()
    {
        if (_viewModel is null || !ReaderPages.Selection.HasSelection) return false;
        var text = await ReaderPages.Selection.GetTextAsync();
        return _viewModel.CopyText(text);
    }

    // ------------------------------------------------------------------ keyboard and back

    private async void Reader_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;
        var modifiers = ModifierKeysProvider();
        var inSearch = ReaderSearchTextBox.IsKeyboardFocusWithin;
        if (modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            e.Handled = true;
            _viewModel.OpenSearch();
            return;
        }

        if (e.Key == Key.Escape && modifiers == ModifierKeys.None)
        {
            if (_viewModel.IsSearchOpen)
            {
                e.Handled = true;
                _viewModel.CloseSearch();
                FocusPages(fromSearch: true);
            }
            else if (ReaderPages.Selection.HasSelection)
            {
                e.Handled = true;
                ReaderPages.Selection.Clear();
            }

            return;
        }

        if (!_viewModel.IsReady) return;
        if (!inSearch && modifiers is ModifierKeys.None or ModifierKeys.Control && e.Key is Key.Home or Key.End)
        {
            // The document's start and end (WPF's ScrollViewer would go sideways without Ctrl).
            e.Handled = true;
            SmoothWheelScrollBehavior.Cancel(ReaderScrollViewer);
            if (e.Key == Key.Home) ReaderScrollViewer.ScrollToTop(); else ReaderScrollViewer.ScrollToBottom();
            return;
        }

        if (!inSearch && e.Key == Key.Space && modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            e.Handled = true;
            if (modifiers == ModifierKeys.Shift) ReaderScrollViewer.PageUp(); else ReaderScrollViewer.PageDown();
            return;
        }

        if (modifiers == ModifierKeys.Control && e.Key == Key.C && !inSearch)
        {
            e.Handled = true; // claimed before the text is read
            await CopySelectionAsync();
            return;
        }

        // The zoom keys zoom the PDF while focus is in the reader (elsewhere they zoom the panel).
        if (modifiers is ModifierKeys.Control or (ModifierKeys.Control | ModifierKeys.Shift))
        {
            switch (e.Key)
            {
                case Key.OemPlus or Key.Add:
                    e.Handled = true;
                    _viewModel.ZoomIn();
                    return;
                case Key.OemMinus or Key.Subtract:
                    e.Handled = true;
                    _viewModel.ZoomOut();
                    return;
                case Key.D0 or Key.NumPad0 when modifiers == ModifierKeys.Control:
                    e.Handled = true;
                    _viewModel.FitWidth();
                    return;
            }
        }
    }

    private void BackButton_OnClick(object sender, RoutedEventArgs e) => _viewModel?.BackCommand.Execute(null);
}
