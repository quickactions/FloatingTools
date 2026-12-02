using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Models;
using FloatingTools.App.SharedUi.Scrolling;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>Maintains independent, context-scoped reading positions for Calendar's scroll regions.</summary>
internal sealed class CalendarScrollPositionKeeper
{
    private readonly CalendarToolView _view;
    private readonly Surface[] _surfaces;
    private CalendarToolViewModel? _owner;
    private CalendarEventsViewModel? _fullEvents;
    private CalendarEventsViewModel? _contextualEvents;
    private bool _dockCaptured;
    private bool _layoutCaptured;
    private int _searchResetGeneration;

    internal CalendarScrollPositionKeeper(CalendarToolView view)
    {
        _view = view;
        _surfaces =
        [
            new(() => _view.MonthScrollViewer, () => _view.MonthDayItems,
                item => ((CalendarDayCellViewModel)item).Date,
                () => _owner is { IsMonthView: true } owner
                    ? (owner.CurrentView, owner.VisibleRangeStart) : null,
                () => [FindKey(_view.MonthDayItems, _owner?.SelectedDate)], true),
            new(() => _view.WeekScrollViewer, () => _view.WeekDayItems,
                item => ((WeekDaySectionViewModel)item).Date,
                () => _owner is { IsWeekView: true } owner
                    ? (owner.CurrentView, owner.VisibleRangeStart) : null,
                () => [FindKey(_view.WeekDayItems, _owner?.SelectedDate)], true),
            new(() => _view.DayPanelScrollViewer, () => _view.DayPanelEventItems,
                item => ((CalendarEntryItemViewModel)item).Id,
                () => _owner?.SelectedDate,
                () => [FindKey(_view.DayPanelEventItems, _owner?.HighlightedEntryId),
                    _owner?.IsEventEditorOpen == true ? _view.EventEditorSection : null]),
            new(() => _view.ContextualEventsScrollViewer,
                () => FindItems(_view.ContextualEventsScrollViewer),
                item => ((CalendarEventListItemViewModel)item).Id,
                () => _owner?.IsContextualEventsOpen == true && _contextualEvents is not null
                    ? (_contextualEvents.RangeStart, _contextualEvents.RangeEnd,
                        _contextualEvents.IsDescending, _contextualEvents) : null),
            new(() => _view.FullEventsBodyScrollViewer,
                () => FindItems(_view.FullEventsBodyScrollViewer),
                item => ((CalendarEventListItemViewModel)item).Id,
                () => _fullEvents is not null
                    ? (_fullEvents.SearchText, _fullEvents.SelectedPreset,
                        _fullEvents.IsDescending) : null)
        ];
        AttachSurfaceListeners();
        _view.Loaded += (_, _) => AttachSurfaceListeners();
        _view.SearchResultsScrollViewer.PreviewMouseWheel += (_, _) => _searchResetGeneration++;
        _view.SearchResultsScrollViewer.PreviewMouseDown += (_, _) => _searchResetGeneration++;
        _view.SearchResultsScrollViewer.PreviewKeyDown += (_, _) => _searchResetGeneration++;
    }

    private void AttachSurfaceListeners()
    {
        foreach (var surface in _surfaces)
        {
            if (surface.Viewer() is not { } viewer
                || ReferenceEquals(surface.AttachedViewer, viewer)) continue;
            surface.AttachedViewer = viewer;
            viewer.PreviewMouseWheel += (_, _) => surface.Cancel();
            viewer.PreviewMouseDown += (_, _) => surface.Cancel();
            viewer.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown
                    or Key.Home or Key.End or Key.Space) surface.Cancel();
            };
            viewer.LayoutUpdated += (_, _) => surface.Apply();
        }
    }

    internal bool IsDayRestorePending => _surfaces[2].IsPending;
    internal int DayCancellationGeneration => _surfaces[2].CancellationGeneration;

    internal void Observe(CalendarToolViewModel? owner)
    {
        if (ReferenceEquals(_owner, owner)) return;
        if (_owner is not null) _owner.PropertyChanged -= OwnerChanged;
        if (_owner is not null) _owner.PresentationChanging -= CaptureModelRefresh;
        if (_owner is not null) _owner.PageChanging -= OnPageChanging;
        AttachEvents(ref _fullEvents, null, FullEventsChanged,
            FullEventsItemsChanging, FullEventsLayoutChanged);
        AttachEvents(ref _contextualEvents, null, ContextualEventsChanged,
            ContextualItemsChanging, ContextualLayoutChanged);
        _owner = owner;
        foreach (var surface in _surfaces) surface.Forget();
        if (owner is null) return;
        owner.PropertyChanged += OwnerChanged;
        owner.PresentationChanging += CaptureModelRefresh;
        owner.PageChanging += OnPageChanging;
        AttachEvents(ref _fullEvents, owner.EventsViewModel, FullEventsChanged,
            FullEventsItemsChanging, FullEventsLayoutChanged);
        AttachEvents(ref _contextualEvents, owner.ContextualEventsViewModel, ContextualEventsChanged,
            ContextualItemsChanging, ContextualLayoutChanged);
        foreach (var surface in _surfaces) surface.RememberContext();
    }

    internal void CaptureDockTransition()
    {
        CaptureLayout();
        _dockCaptured = true;
    }

    internal void EndDockTransition()
    {
        _dockCaptured = false;
        _layoutCaptured = false;
    }

    internal void CaptureLayout()
    {
        if (_dockCaptured || _layoutCaptured) return;
        _layoutCaptured = true;
        foreach (var surface in _surfaces) surface.Capture();
    }

    private void CaptureModelRefresh()
    {
        if (_layoutCaptured)
        {
            // An explicit panel transition already owns the pre-change anchor.
            return;
        }
        foreach (var surface in _surfaces) surface.Capture();
    }

    internal void RestoreLayout()
    {
        _layoutCaptured = false;
        foreach (var surface in _surfaces) surface.Schedule();
    }

    internal void CancelDayRestore() => _surfaces[2].Cancel();

    internal void CancelAll()
    {
        foreach (var surface in _surfaces) surface.Cancel();
    }

    private void OwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_owner is null) return;
        if (e.PropertyName == nameof(CalendarToolViewModel.EventsViewModel))
            AttachEvents(ref _fullEvents, _owner.EventsViewModel, FullEventsChanged,
                FullEventsItemsChanging, FullEventsLayoutChanged);
        if (e.PropertyName == nameof(CalendarToolViewModel.ContextualEventsViewModel))
            AttachEvents(ref _contextualEvents, _owner.ContextualEventsViewModel, ContextualEventsChanged,
                ContextualItemsChanging, ContextualLayoutChanged);

        if (e.PropertyName is nameof(CalendarToolViewModel.MonthDays)
            or nameof(CalendarToolViewModel.WeekDays)
            or nameof(CalendarToolViewModel.DayPanel)
            or nameof(CalendarToolViewModel.SelectedDate)
            or nameof(CalendarToolViewModel.VisibleRangeStart)
            or nameof(CalendarToolViewModel.IsContextualEventsOpen)
            or nameof(CalendarToolViewModel.EventsViewModel)
            or nameof(CalendarToolViewModel.ContextualEventsViewModel))
        {
            foreach (var surface in _surfaces) surface.OnModelChange();
        }
        if (e.PropertyName is nameof(CalendarToolViewModel.SearchText))
            ResetSearchResults();
        if (e.PropertyName is nameof(CalendarToolViewModel.IsEventEditorOpen)
            && _owner.IsEventEditorOpen)
            CancelDayRestore();
    }

    private void OnPageChanging(CalendarPage next)
    {
        if (_owner?.CurrentPage == CalendarPage.Events)
            _surfaces[4].Capture();
        if (next == CalendarPage.Events)
            _surfaces[4].Schedule();
        else
            _surfaces[4].Cancel();
    }

    private void FullEventsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CalendarEventsViewModel.Items)
            or nameof(CalendarEventsViewModel.SearchText)
            or nameof(CalendarEventsViewModel.SelectedPreset)
            or nameof(CalendarEventsViewModel.IsDescending))
            _surfaces[4].OnModelChange();
    }

    private void ContextualEventsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CalendarEventsViewModel.Items)
            or nameof(CalendarEventsViewModel.IsDescending)
            or nameof(CalendarEventsViewModel.RangeStart)
            or nameof(CalendarEventsViewModel.RangeEnd))
            _surfaces[3].OnModelChange();
    }

    private static void AttachEvents(ref CalendarEventsViewModel? old,
        CalendarEventsViewModel? next, PropertyChangedEventHandler handler,
        Action changing, Action changed)
    {
        if (ReferenceEquals(old, next)) return;
        if (old is not null)
        {
            old.PropertyChanged -= handler;
            old.ItemsChanging -= changing;
            old.ItemsLayoutChanged -= changed;
        }
        old = next;
        if (next is not null)
        {
            next.PropertyChanged += handler;
            next.ItemsChanging += changing;
            next.ItemsLayoutChanged += changed;
        }
    }

    private void FullEventsItemsChanging() => _surfaces[4].Capture();
    private void ContextualItemsChanging() => _surfaces[3].Capture();
    private void FullEventsLayoutChanged() => _surfaces[4].Schedule();
    private void ContextualLayoutChanged() => _surfaces[3].Schedule();

    private void ResetSearchResults()
    {
        var viewer = _view.SearchResultsScrollViewer;
        var generation = ++_searchResetGeneration;
        viewer.ScrollToTop();
        _view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
            () =>
            {
                if (generation == _searchResetGeneration) viewer.ScrollToTop();
            });
    }

    private static ItemsControl? FindItems(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is ItemsControl { Name: "ContextualEventItems" } items) return items;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindItems(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private static FrameworkElement? FindKey(ItemsControl items, object? key)
    {
        if (key is null) return null;
        for (var i = 0; i < items.Items.Count; i++)
        {
            object? itemKey = items.Items[i] switch
            {
                CalendarDayCellViewModel day => day.Date,
                WeekDaySectionViewModel week => week.Date,
                CalendarEntryItemViewModel entry => entry.Id,
                _ => null
            };
            if (Equals(itemKey, key))
                return items.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
        }
        return null;
    }

    private sealed class Surface(
        Func<ScrollViewer?> viewer, Func<ItemsControl?> items,
        Func<object, object> keyOf, Func<object?> context,
        Func<FrameworkElement?[]>? important = null,
        bool revealImportantOnReset = false)
    {
        private const double OffsetTolerance = 0.01;
        private KeyedScrollAnchor<object>? _anchor;
        private object? _context;
        private object? _capturedContext;
        private double _rawOffset;
        private int _generation;
        private int _cancellationGeneration;
        private bool _pending;
        private bool _applying;
        private bool[] _importantVisible = [];
        private bool _resetReveal;
        internal Func<ScrollViewer?> Viewer => viewer;
        internal ScrollViewer? AttachedViewer { get; set; }
        internal bool IsPending => _pending;
        internal int CancellationGeneration => _cancellationGeneration;

        internal void RememberContext() => _context = context();

        internal void Forget()
        {
            Cancel();
            _anchor = null;
            _context = null;
            _capturedContext = null;
            _importantVisible = [];
            _rawOffset = 0;
            _resetReveal = false;
        }

        internal void Cancel()
        {
            _pending = false;
            _generation++;
            _cancellationGeneration++;
            _resetReveal = false;
        }

        internal void Capture()
        {
            if (_pending) return;
            var current = context();
            if (current is null || viewer() is not { IsVisible: true } scroll) return;
            if (_context is not null && !Equals(current, _context)) return;
            _context ??= current;
            _capturedContext = current;
            _rawOffset = scroll.VerticalOffset;
            _anchor = items() is { } list
                ? KeyedScrollAnchor<object>.Capture(scroll, list, keyOf) : null;
            _importantVisible = important?.Invoke().Select(element =>
                element is not null && IsVisibleIn(element, scroll)).ToArray() ?? [];
        }

        internal void OnModelChange()
        {
            var current = context();
            if (!Equals(current, _context))
            {
                Cancel();
                _context = current;
                _anchor = null;
                _capturedContext = null;
                _rawOffset = 0;
                _resetReveal = revealImportantOnReset;
                if (current is not null) Schedule(reset: true);
                return;
            }
            if (current is null) return;
            Capture();
            Schedule();
        }

        internal void Schedule(bool reset = false)
        {
            if (context() is null || viewer() is not { } scroll
                || (!reset && _capturedContext is null)) return;
            if (!reset && _capturedContext is not null
                && !Equals(context(), _capturedContext)) return;
            _pending = true;
            var generation = ++_generation;
            scroll.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (generation != _generation) return;
                Apply();
                if (generation == _generation)
                {
                    _pending = false;
                    _resetReveal = false;
                }
            });
        }

        internal void Apply()
        {
            if (!_pending || _applying || viewer() is not { IsVisible: true } scroll) return;
            if (!Equals(context(), _context))
            {
                Cancel();
                return;
            }
            _applying = true;
            try
            {
                var offset = _anchor is not null && items() is { } list
                    ? _anchor.ResolveOffset(scroll, list, keyOf)
                    : Math.Clamp(_rawOffset, 0, scroll.ScrollableHeight);
                // Apply runs on every layout pass while a restore is pending, and
                // ScrollToVerticalOffset invalidates arrange even when the offset is already
                // current, so an unconditional call kept layout looping (up to WPF's pass limit,
                // about 40 ms on every switch to Calendar) until the restore completed.
                if (Math.Abs(scroll.VerticalOffset - offset) > OffsetTolerance)
                    scroll.ScrollToVerticalOffset(offset);
                if (important is not null)
                {
                    var elements = important();
                    for (var i = 0; i < Math.Min(elements.Length, _importantVisible.Length); i++)
                    {
                        var element = elements[i];
                        if ((_resetReveal || _importantVisible[i]) && element is not null
                            && element.IsVisible && !IsVisibleIn(element, scroll))
                            RevealMinimally(element, scroll);
                    }
                }
            }
            finally { _applying = false; }
        }

        private static bool IsVisibleIn(FrameworkElement element, ScrollViewer scroll)
        {
            if (!element.IsVisible || element.ActualHeight <= 0) return false;
            var top = element.TranslatePoint(new Point(), scroll).Y;
            return top + element.ActualHeight > 0 && top < scroll.ViewportHeight;
        }

        private static void RevealMinimally(FrameworkElement element, ScrollViewer scroll)
        {
            var top = element.TranslatePoint(new Point(), scroll).Y;
            if (top + element.ActualHeight <= 0)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + top
                    + element.ActualHeight - 2);
            else if (top >= scroll.ViewportHeight)
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + top
                    - scroll.ViewportHeight + 2);
        }
    }
}
