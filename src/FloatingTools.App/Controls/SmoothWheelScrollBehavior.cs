using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FloatingTools.App.Controls;

public static class SmoothWheelScrollBehavior
{
    public const double PixelsPerWheelDetent = 20;
    public const double MaximumPixelsPerEvent = 40;
    private const double SettleThreshold = 0.2;
    private const double ResponseTimeMilliseconds = 42;
    private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> States = new();

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothWheelScrollBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    /// <summary>
    /// How far one wheel notch scrolls this viewer (DIPs); a single event moves at most twice
    /// that. The panel's default is <see cref="PixelsPerWheelDetent"/>; the PDF reader reads
    /// whole pages and uses a longer step.
    /// </summary>
    public static readonly DependencyProperty DetentPixelsProperty =
        DependencyProperty.RegisterAttached(
            "DetentPixels",
            typeof(double),
            typeof(SmoothWheelScrollBehavior),
            new PropertyMetadata(PixelsPerWheelDetent));

    public static void SetDetentPixels(DependencyObject element, double value) =>
        element.SetValue(DetentPixelsProperty, value);

    public static double GetDetentPixels(DependencyObject element) =>
        (double)element.GetValue(DetentPixelsProperty);

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static bool IsUserScrollActive(ScrollViewer viewer) =>
        States.TryGetValue(viewer, out var state) && state.IsActive && !state.IsProgrammatic;

    public static void Cancel(ScrollViewer viewer)
    {
        if (States.TryGetValue(viewer, out var state)) state.Stop();
    }

    public static void ScrollToEndSmoothly(ScrollViewer viewer)
    {
        var state = States.GetValue(viewer, static value => new ScrollState(value));
        state.MoveTo(viewer.ScrollableHeight, isProgrammatic: true);
    }

    public static double NormalizeDelta(int wheelDelta) => NormalizeDelta(wheelDelta, PixelsPerWheelDetent);

    public static double NormalizeDelta(int wheelDelta, double detentPixels)
    {
        var pixels = wheelDelta / (double)Mouse.MouseWheelDeltaForOneLine
            * detentPixels;
        return Math.Clamp(
            pixels,
            -detentPixels * (MaximumPixelsPerEvent / PixelsPerWheelDetent),
            detentPixels * (MaximumPixelsPerEvent / PixelsPerWheelDetent));
    }

    public static double CalculateTargetOffset(
        double currentTarget,
        double movement,
        double scrollableHeight) =>
        Math.Clamp(currentTarget - movement, 0, Math.Max(0, scrollableHeight));

    public static double InterpolateOffset(
        double currentOffset,
        double targetOffset,
        double elapsedMilliseconds)
    {
        if (Math.Abs(targetOffset - currentOffset) <= SettleThreshold)
        {
            return targetOffset;
        }

        var elapsed = Math.Clamp(elapsedMilliseconds, 1, 50);
        var response = 1 - Math.Exp(-elapsed / ResponseTimeMilliseconds);
        return currentOffset + ((targetOffset - currentOffset) * response);
    }

    private static void OnIsEnabledChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs e)
    {
        if (dependencyObject is not ScrollViewer viewer)
        {
            return;
        }

        if (e.NewValue is true)
        {
            viewer.PreviewMouseWheel += OnPreviewMouseWheel;
            viewer.Unloaded += OnViewerUnloaded;
        }
        else
        {
            viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            viewer.Unloaded -= OnViewerUnloaded;
            if (States.TryGetValue(viewer, out var state))
            {
                state.Stop();
            }
        }
    }

    private static void OnViewerUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer viewer && States.TryGetValue(viewer, out var state))
        {
            state.Stop();
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer
            || e.Handled
            || ShouldPreserveTextEditorScrolling(
                e.OriginalSource as DependencyObject,
                viewer)
            || IsOverANestedScroller(e.OriginalSource as DependencyObject, viewer))
        {
            return;
        }

        var state = States.GetValue(viewer, static value => new ScrollState(value));
        var movement = NormalizeDelta(e.Delta, GetDetentPixels(viewer));
        var targetOffset = CalculateTargetOffset(
            state.IsActive ? state.TargetOffset : viewer.VerticalOffset,
            movement,
            viewer.ScrollableHeight);
        if (Math.Abs(targetOffset - viewer.VerticalOffset) < 0.01 && !state.IsActive)
        {
            return;
        }

        state.MoveTo(targetOffset);
        e.Handled = true;
    }

    private static bool ShouldPreserveTextEditorScrolling(
        DependencyObject? source,
        ScrollViewer boundary)
    {
        for (var current = source; current is not null; current = GetParent(current))
        {
            if (current is TextBoxBase textBox
                && textBox is TextBox { AcceptsReturn: true }
                && ScrollViewer.GetVerticalScrollBarVisibility(textBox)
                    != ScrollBarVisibility.Disabled)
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

    /// <summary>
    /// N7E: the wheel belongs to the nearest scroller under the pointer. PreviewMouseWheel
    /// tunnels from the outside in, so an outer viewer hears it first, and the route runs on
    /// out of a popup (an open dropdown's list) through the control that owns it. An outer
    /// viewer leaves the wheel to a nested one that can scroll: otherwise it would scroll the
    /// page under an open dropdown, whose list never moves and which the page's scrolling
    /// then closes (ComboBoxScrollDismissBehavior).
    /// </summary>
    private static bool IsOverANestedScroller(DependencyObject? source, ScrollViewer boundary)
    {
        for (var current = source; current is not null && !ReferenceEquals(current, boundary); current = GetUiParent(current))
        {
            if (current is ScrollViewer nested && nested.ScrollableHeight > 0) return true;
        }

        return false;
    }

    // As GetParent, but on out of a popup to the Popup (and so to what holds it).
    private static DependencyObject? GetUiParent(DependencyObject current) =>
        GetParent(current) ?? (current as FrameworkElement)?.Parent;

    private static DependencyObject? GetParent(DependencyObject current) =>
        current is FrameworkContentElement contentElement
            ? contentElement.Parent
            : VisualTreeHelper.GetParent(current);

    private sealed class ScrollState(ScrollViewer viewer)
    {
        private TimeSpan? _lastRenderingTime;

        public double TargetOffset { get; private set; }

        public bool IsActive { get; private set; }

        public bool IsProgrammatic { get; private set; }

        public void MoveTo(double targetOffset, bool isProgrammatic = false)
        {
            TargetOffset = targetOffset;
            IsProgrammatic = isProgrammatic;
            if (IsActive)
            {
                return;
            }

            IsActive = true;
            _lastRenderingTime = null;
            CompositionTarget.Rendering += OnRendering;
        }

        public void Stop()
        {
            if (!IsActive)
            {
                return;
            }

            CompositionTarget.Rendering -= OnRendering;
            IsActive = false;
            _lastRenderingTime = null;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!viewer.IsLoaded)
            {
                Stop();
                return;
            }

            TargetOffset = Math.Clamp(TargetOffset, 0, viewer.ScrollableHeight);
            var renderingTime = (e as RenderingEventArgs)?.RenderingTime;
            var elapsed = renderingTime is { } current && _lastRenderingTime is { } previous
                ? (current - previous).TotalMilliseconds
                : 16;
            _lastRenderingTime = renderingTime;

            var next = InterpolateOffset(viewer.VerticalOffset, TargetOffset, elapsed);
            viewer.ScrollToVerticalOffset(next);
            if (Math.Abs(TargetOffset - next) <= SettleThreshold)
            {
                viewer.ScrollToVerticalOffset(TargetOffset);
                Stop();
            }
        }
    }
}
