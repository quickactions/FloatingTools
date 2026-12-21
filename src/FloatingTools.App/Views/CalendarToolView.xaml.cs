using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.SharedUi.Popups;
using FloatingTools.App.SharedUi.Text;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

public partial class CalendarToolView : UserControl
{
    private readonly PopupAnchorService _popupAnchorService;
    private CalendarToolViewModel? _viewModel;
    private bool _dayPanelHandleDragged;
    private bool _hasUserSizedDayPanel;
    private double _userDayPanelHeight;
    private bool _isFullEventsSearchOpen;
    private bool _isTopDocked;
    private readonly CalendarScrollPositionKeeper _scrollPositionKeeper;

    internal ScrollViewer? FullEventsBodyScrollViewer
    {
        get
        {
            CalendarEventsShell.ApplyTemplate();
            return CalendarEventsShell.Template?.FindName(
                "BodyScrollViewer", CalendarEventsShell) as ScrollViewer;
        }
    }

    public static readonly DependencyProperty IsTopDockedProperty =
        DependencyProperty.Register(nameof(IsTopDocked), typeof(bool), typeof(CalendarToolView));

    public bool IsTopDocked
    {
        get => (bool)GetValue(IsTopDockedProperty);
        private set => SetValue(IsTopDockedProperty, value);
    }

    public static readonly DependencyProperty IsTopStandardDockedProperty =
        DependencyProperty.Register(nameof(IsTopStandardDocked), typeof(bool), typeof(CalendarToolView));

    public bool IsTopStandardDocked
    {
        get => (bool)GetValue(IsTopStandardDockedProperty);
        private set => SetValue(IsTopStandardDockedProperty, value);
    }

    public CalendarToolView()
    {
        InitializeComponent();
        _scrollPositionKeeper = new CalendarScrollPositionKeeper(this);
        _popupAnchorService = new PopupAnchorService(() => CalendarPopupHost);
        DayPanelScrollViewer.AddHandler(FrameworkElement.RequestBringIntoViewEvent,
            new RequestBringIntoViewEventHandler(DayPanel_OnRequestBringIntoView), true);
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += CalendarToolView_OnSizeChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Subscribe(DataContext as CalendarToolViewModel);
        UpdateCalendarLayout();
        UpdateDayPanelSizing();
    }

    // A dock move hides and re-shows the panel: the event editor keeps its caret and undo history.
    private bool _isDockTransition;
    internal void CaptureDockTransitionScroll()
    {
        _isDockTransition = true;
        _scrollPositionKeeper.CaptureDockTransition();
    }

    internal void ClearDockTransitionScroll()
    {
        _isDockTransition = false;
        _scrollPositionKeeper.EndDockTransition();
    }
    internal void CaptureLayoutChange() => _scrollPositionKeeper.CaptureLayout();
    internal void RestoreLayoutChange() => _scrollPositionKeeper.RestoreLayout();
    internal bool IsDayScrollRestorePending => _scrollPositionKeeper.IsDayRestorePending;

    public void SetTopDocked(bool isTopDocked, PanelSizePreset preset)
    {
        _isTopDocked = isTopDocked;
        IsTopDocked = isTopDocked;
        IsTopStandardDocked = isTopDocked && preset == PanelSizePreset.Standard;
        // Same scroll model in both docks: navigation and Today stay fixed and only the
        // period region scrolls. Top keeps the month at its full-size height by giving
        // the scrolling content a minimum, since the docked day panel replaces the overlay inset.
        Grid.SetRowSpan(CalendarMainContent, isTopDocked ? 1 : 2);
        Grid.SetRow(DayPanelOverlay, isTopDocked ? 1 : 0);
        Grid.SetRowSpan(DayPanelOverlay, isTopDocked ? 1 : 2);
        MonthOverlayInset.Visibility = isTopDocked ? Visibility.Collapsed : Visibility.Visible;
        WeekOverlayInset.Visibility = isTopDocked ? Visibility.Collapsed : Visibility.Visible;
        MonthContentLayer.MinHeight = isTopDocked
            ? PanelSizeCalculator.GetRequestedActiveToolSize(preset).Height
                - PanelZoomCalculator.ActiveToolHeaderHeight - 34 - 12 - TopDockFixedRowsHeight
            : 0;
        var bodyHeight = PanelSizeCalculator.GetRequestedActiveToolSize(preset, DockSide.Top).Height
            - PanelZoomCalculator.ActiveToolHeaderHeight - 34 - 12;
        CalendarBody.MinHeight = isTopDocked ? bodyHeight : 0;
        CalendarBody.Height = isTopDocked ? bodyHeight : double.NaN;
        UpdateDayPanelSizing();
    }

    public void FocusSearch()
    {
        if (DataContext is CalendarToolViewModel { IsEventsPage: true })
        {
            _isFullEventsSearchOpen = true;
            UpdateFullEventsToolbar();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                FullEventsSearchTextBox.Focus();
                FullEventsSearchTextBox.SelectAll();
            });
            return;
        }
        if (DataContext is CalendarToolViewModel { IsHeaderExpanded: false } viewModel)
        {
            viewModel.ToggleHeaderCommand.Execute(null);
        }

        Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            () =>
            {
                CalendarSearchTextBox.Focus();
                CalendarSearchTextBox.SelectAll();
            });
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _popupAnchorService.Close();
        Unsubscribe();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Unsubscribe();
        if (IsLoaded)
        {
            Subscribe(e.NewValue as CalendarToolViewModel);
        }
    }

    private void Subscribe(CalendarToolViewModel? viewModel)
    {
        if (viewModel is null || ReferenceEquals(viewModel, _viewModel))
        {
            return;
        }

        _viewModel = viewModel;
        _scrollPositionKeeper.Observe(viewModel);
        _viewModel.EntryVisibilityRequested += OnEntryVisibilityRequested;
        _viewModel.EventEditorHistoryResetRequested += OnEventEditorHistoryResetRequested;
        _viewModel.SetLayoutMode(CalendarLayoutModeResolver.Resolve(ActualWidth));
    }

    private void Unsubscribe()
    {
        if (_viewModel is not null)
        {
            _viewModel.EntryVisibilityRequested -= OnEntryVisibilityRequested;
            _viewModel.EventEditorHistoryResetRequested -= OnEventEditorHistoryResetRequested;
            _viewModel = null;
        }
        _scrollPositionKeeper.Observe(null);
    }

    private void OnEventEditorHistoryResetRequested() =>
        GroupedTextHistory.Reset(EventEditorTextBox);

    private void ViewSelectorButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_popupAnchorService.IsOpen)
        {
            _popupAnchorService.Close();
            return;
        }

        ShowPopup(
            ViewSelectorButton,
            "CalendarViewSelectorPopupTemplate",
            DataContext);
    }

    private void EventActionsButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CalendarEntryItemViewModel entry }
            || DataContext is not CalendarToolViewModel owner)
        {
            return;
        }

        ShowPopup(
            (Button)sender,
            "CalendarEventActionsPopupTemplate",
            new EventActionsContext(owner, entry));
        e.Handled = true;
    }

    private void ShowPopup(FrameworkElement target, string templateKey, object? dataContext)
    {
        var template = (DataTemplate)Resources[templateKey];
        var content = (FrameworkElement)template.LoadContent();
        content.DataContext = dataContext;
        _popupAnchorService.Show(new PopupAnchorRequest(target, content, CalendarRoot)
        {
            PreferredPlacement = PopupAnchorPreferredPlacement.Below,
            Gap = 4,
            EdgeMargin = 5,
            CloseOnExternalClick = true,
            SingleInstance = true
        });
    }

    private void PopupOption_OnClick(object sender, RoutedEventArgs e) =>
        _popupAnchorService.Close();

    private void CalendarPeriodRegion_OnMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source
            || HasInteractiveAncestor(source, CalendarPeriodRegion))
        {
            return;
        }

        if (_viewModel?.ClearSelectionCommand.CanExecute(null) == true)
        {
            _viewModel.ClearSelectionCommand.Execute(null);
        }
    }

    private void ContextualEventRow_OnMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2
            || sender is not FrameworkElement { DataContext: CalendarEventListItemViewModel item }
            || e.OriginalSource is DependencyObject source
                && HasButtonAncestor(source, (DependencyObject)sender))
        {
            return;
        }

        var events = (_viewModel ?? DataContext as CalendarToolViewModel) is { } owner
            ? owner.IsEventsPage ? owner.EventsViewModel : owner.ContextualEventsViewModel
            : null;
        if (events?.ActivateEventCommand.CanExecute(item) == true)
        {
            events.ActivateEventCommand.Execute(item);
            e.Handled = true;
        }
    }

    private static bool HasButtonAncestor(DependencyObject source, DependencyObject boundary)
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is ButtonBase)
            {
                return true;
            }

            if (ReferenceEquals(current, boundary))
            {
                break;
            }
        }

        return false;
    }

    private static bool HasInteractiveAncestor(
        DependencyObject source,
        DependencyObject boundary)
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is ButtonBase or TextBoxBase or ScrollBar or Thumb)
            {
                return true;
            }

            if (current is FrameworkElement
                {
                    DataContext: CalendarDayCellViewModel
                        or WeekDaySectionViewModel
                        or CalendarEntryItemViewModel
                        or string
                })
            {
                return true;
            }

            if (ReferenceEquals(current, boundary))
            {
                break;
            }
        }

        return false;
    }

    private static DependencyObject? GetParent(DependencyObject value) =>
        value is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(value)
            : LogicalTreeHelper.GetParent(value);

    private void CalendarToolView_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        CaptureLayoutChange();
        UpdateCalendarLayout();
        RestoreLayoutChange();
    }

    private void CalendarPeriodRegion_OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateDayPanelSizing();

    private void FullEventsToolbar_OnSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFullEventsToolbar();

    private void UpdateCalendarLayout()
    {
        var layoutMode = CalendarLayoutModeResolver.Resolve(ActualWidth);
        (_viewModel ?? DataContext as CalendarToolViewModel)?.SetLayoutMode(layoutMode);
        UpdateDayPanelSizing();
        UpdateFullEventsToolbar();
    }

    private void UpdateDayPanelSizing()
    {
        var regionHeight = GetDayPanelRegionHeight();
        if (regionHeight <= 0)
        {
            return;
        }

        var maximumHeight = CalendarDayPanelSizing.GetMaximumHeight(regionHeight);
        var layoutMode = GetDayPanelMinimumLayoutMode();
        var minimumHeight = CalendarDayPanelSizing.GetMinimumHeight(
            layoutMode,
            (_viewModel ?? DataContext as CalendarToolViewModel)?.IsEventEditorOpen == true);
        DayPanelExpandedContent.MaxHeight = Math.Max(
            maximumHeight,
            minimumHeight);
        if (_hasUserSizedDayPanel)
        {
            _userDayPanelHeight = CalendarDayPanelSizing.Clamp(
                _userDayPanelHeight,
                maximumHeight,
                minimumHeight);
            DayPanelExpandedContent.Height = _userDayPanelHeight;
            return;
        }

        DayPanelExpandedContent.Height = CalendarDayPanelSizing.GetDefaultHeight(
            regionHeight,
            layoutMode);
    }

    private const double TopDockFixedRowsHeight = 38 + 25;

    private double GetDayPanelRegionHeight() => _isTopDocked
        ? CalendarBody.ActualHeight - TopDockFixedRowsHeight
        : CalendarPeriodRegion.ActualHeight;

    private CalendarLayoutMode GetDayPanelMinimumLayoutMode() => IsTopStandardDocked
        ? CalendarLayoutMode.Compact
        : CalendarLayoutModeResolver.Resolve(ActualWidth);

    private void UpdateFullEventsToolbar()
    {
        if (FullEventsSearchHost is null || FullEventsFilterControls is null) return;
        var wide = CalendarLayoutModeResolver.Resolve(ActualWidth) == CalendarLayoutMode.Large;
        var hasQuery = (DataContext as CalendarToolViewModel)?.EventsViewModel?.SearchText.Length > 0;
        var searchVisible = wide || _isFullEventsSearchOpen || hasQuery;
        FullEventsSearchButton.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        FullEventsSearchHost.Visibility = searchVisible ? Visibility.Visible : Visibility.Collapsed;
        FullEventsFilterControls.Visibility = wide || !searchVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FullEventsSearchButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (FullEventsSearchHost.IsVisible) CloseFullEventsSearch();
        else FocusSearch();
    }

    private void FullEventsCloseSearchButton_OnClick(object sender, RoutedEventArgs e) => CloseFullEventsSearch();

    private void CloseFullEventsSearch()
    {
        if (DataContext is CalendarToolViewModel { EventsViewModel: { } events }) events.SearchText = string.Empty;
        GroupedTextHistory.Reset(FullEventsSearchTextBox);
        _isFullEventsSearchOpen = false;
        UpdateFullEventsToolbar();
        if (FullEventsSearchButton.IsVisible) FullEventsSearchButton.Focus();
        else FullEventsSearchTextBox.Focus();
    }

    private void CalendarSearchTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        GroupedTextHistory.CloseGroup(CalendarSearchTextBox);

        if (_viewModel?.SubmitSearchCommand.CanExecute(null) == true)
        {
            _viewModel.SubmitSearchCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void EventEditorTextBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (sender is TextBox textBox && TryCancelEmptyAddEditor(e.Key, textBox.Text))
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _viewModel.SaveEventCommand.CanExecute(null))
        {
            GroupedTextHistory.CloseGroup(EventEditorTextBox);
            _viewModel.SaveEventCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape
            && _viewModel.CancelEventEditorCommand.CanExecute(null))
        {
            _viewModel.CancelEventEditorCommand.Execute(null);
            e.Handled = true;
        }
    }

    internal bool TryCancelEmptyAddEditor(Key key, string? text)
    {
        var viewModel = _viewModel ?? DataContext as CalendarToolViewModel;
        if (key is not (Key.Back or Key.Delete)
            || !string.IsNullOrEmpty(text)
            || viewModel?.IsAddingEvent != true
            || !viewModel.CancelEventEditorCommand.CanExecute(null))
        {
            return false;
        }

        viewModel.CancelEventEditorCommand.Execute(null);
        return true;
    }

    private void DayPanelSplitter_OnDragDelta(object sender, DragDeltaEventArgs e)
    {
        _scrollPositionKeeper.CancelDayRestore();
        if ((_viewModel ?? DataContext as CalendarToolViewModel)?.IsCompactPanelExpanded != true)
        {
            return;
        }

        _dayPanelHandleDragged = true;
        var layoutMode = GetDayPanelMinimumLayoutMode();
        var minimumHeight = CalendarDayPanelSizing.GetMinimumHeight(
            layoutMode,
            (_viewModel ?? DataContext as CalendarToolViewModel)?.IsEventEditorOpen == true);
        var requestedHeight = CalendarDayPanelSizing.Clamp(
            DayPanelExpandedContent.ActualHeight - e.VerticalChange,
            CalendarDayPanelSizing.GetMaximumHeight(GetDayPanelRegionHeight()),
            minimumHeight);
        _hasUserSizedDayPanel = true;
        _userDayPanelHeight = requestedHeight;
        DayPanelExpandedContent.Height = requestedHeight;
    }

    private void DayPanelSplitter_OnPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e) => _dayPanelHandleDragged = false;

    private void DayPanelSplitter_OnPreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        if (!_dayPanelHandleDragged)
        {
            ToggleDayPanel();
        }
    }

    private void DayPanelSplitter_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space))
        {
            return;
        }

        ToggleDayPanel();
        e.Handled = true;
    }

    private void ToggleDayPanel()
    {
        var viewModel = _viewModel ?? DataContext as CalendarToolViewModel;
        if (viewModel?.IsContextualEventsOpen == true)
        {
            viewModel.CloseContextualEventsCommand.Execute(null);
            return;
        }
        if (viewModel?.ToggleDayPanelCommand.CanExecute(null) == true)
        {
            viewModel.ToggleDayPanelCommand.Execute(null);
        }
    }

    private void EventEditorTextBox_OnIsVisibleChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        if (_isDockTransition) return;
        if (sender is TextBox editor) GroupedTextHistory.Reset(editor);
        if (e.NewValue is true && sender is TextBox textBox)
        {
            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                () =>
                {
                    textBox.Focus();
                    textBox.CaretIndex = textBox.Text.Length;
                    if (!_scrollPositionKeeper.IsDayRestorePending
                        && (_viewModel ?? DataContext as CalendarToolViewModel)?.IsAddingEvent == true)
                    {
                        ScrollEventEditorIntoView(EventEditorSection);
                    }
                });
        }
    }

    private void DayPanel_OnRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_scrollPositionKeeper.IsDayRestorePending
            && e.OriginalSource is DependencyObject source
            && (ReferenceEquals(source, EventEditorSection)
                || EventEditorSection.IsAncestorOf(source)))
            e.Handled = true;
    }

    internal void ScrollEventEditorIntoView(FrameworkElement editorBlock)
    {
        DayPanelScrollViewer.UpdateLayout();
        editorBlock.BringIntoView(new Rect(editorBlock.RenderSize));
        DayPanelScrollViewer.UpdateLayout();

        var blockTop = editorBlock.TranslatePoint(new Point(), DayPanelScrollViewer).Y;
        var preferredTop = Math.Max(
            0,
            (DayPanelScrollViewer.ViewportHeight - editorBlock.ActualHeight) * 0.65);
        var targetOffset = Math.Clamp(
            DayPanelScrollViewer.VerticalOffset + blockTop - preferredTop,
            0,
            DayPanelScrollViewer.ScrollableHeight);
        DayPanelScrollViewer.ScrollToVerticalOffset(targetOffset);
    }

    private void OnEntryVisibilityRequested(Guid entryId)
    {
        // Activation is an explicit navigation request and wins immediately. A newly
        // saved entry has no highlight: let the pending reading-anchor restore finish
        // first, then reveal the entry only if it is outside the viewport.
        var addedEntry = (_viewModel ?? DataContext as CalendarToolViewModel)?
            .HighlightedEntryId != entryId;
        if (!addedEntry) _scrollPositionKeeper.CancelDayRestore();
        var cancellationGeneration = _scrollPositionKeeper.DayCancellationGeneration;
        Dispatcher.BeginInvoke(addedEntry ? DispatcherPriority.ContextIdle
            : DispatcherPriority.Loaded, () =>
        {
            if (!IsVisible || cancellationGeneration !=
                _scrollPositionKeeper.DayCancellationGeneration) return;
            var element = FindDescendants<FrameworkElement>(DayPanelEventItems)
                .FirstOrDefault(candidate => candidate.DataContext is CalendarEntryItemViewModel entry
                    && entry.Id == entryId);
            if (element is null) return;
            DayPanelScrollViewer.UpdateLayout();
            var top = element.TranslatePoint(new Point(), DayPanelScrollViewer).Y;
            if (top + element.ActualHeight <= 0)
                DayPanelScrollViewer.ScrollToVerticalOffset(
                    DayPanelScrollViewer.VerticalOffset + top);
            else if (top >= DayPanelScrollViewer.ViewportHeight)
                DayPanelScrollViewer.ScrollToVerticalOffset(
                    DayPanelScrollViewer.VerticalOffset + top
                    + Math.Min(element.ActualHeight, DayPanelScrollViewer.ViewportHeight)
                    - DayPanelScrollViewer.ViewportHeight);
        });
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in FindDescendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private sealed record EventActionsContext(
        CalendarToolViewModel Owner,
        CalendarEntryItemViewModel Entry);
}
