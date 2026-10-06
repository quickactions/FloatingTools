using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FloatingTools.App.Controls;

namespace FloatingTools.App.SharedUi.Scrolling;

/// <summary>
/// Keeps a scrolling feed attached to its latest content until the user moves away.
/// Layout changes and application scroll commands never count as user intent.
/// </summary>
internal sealed class ScrollAnchorController(ScrollViewer viewer, ItemsControl items)
{
    public const double AttachThreshold = 12;

    private readonly ScrollViewer _viewer = viewer;
    private readonly ItemsControl _items = items;
    private ReadingAnchor? _readingAnchor;
    private bool _userScrollPending;
    private bool _scrollbarPointerDown;
    private bool _followQueued;
    private bool _restoreQueued;
    private int _programmaticDepth;
    private int _generation;

    private sealed record ReadingAnchor(object? Item, double RelativeTop, double Offset);

    public bool IsAttached { get; private set; } = true;
    public bool HasUnseenContent { get; private set; }
    public bool IsReturnAvailable => !IsAttached;
    public event EventHandler? StateChanged;

    public void NotifyContentAdded()
    {
        if (IsAttached)
        {
            QueueFollow();
            return;
        }

        if (!HasUnseenContent)
        {
            HasUnseenContent = true;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        QueueRestore();
    }

    public void RevealNewContent() => ReturnToAnchor(smooth: false);

    public void ReturnToAnchor() => ReturnToAnchor(smooth: true);

    private void ReturnToAnchor(bool smooth)
    {
        _generation++;
        _followQueued = false;
        _restoreQueued = false;
        _readingAnchor = null;
        _userScrollPending = false;
        SetAttached(true);
        if (smooth && _viewer.IsLoaded && _viewer.ScrollableHeight > _viewer.VerticalOffset)
        {
            SmoothWheelScrollBehavior.ScrollToEndSmoothly(_viewer);
        }
        else
        {
            QueueFollow();
        }
    }

    public void ResetForNewContext()
    {
        SmoothWheelScrollBehavior.Cancel(_viewer);
        ReturnToAnchor(smooth: false);
    }

    public void RecordWheel(int delta)
    {
        if (delta == 0) return;
        _userScrollPending = true;
        if (delta > 0 && _viewer.VerticalOffset > 0)
            Detach();
    }

    public void RecordKeyboardScroll(Key key)
    {
        if (key is not (Key.PageUp or Key.PageDown or Key.Up or Key.Down
            or Key.Home or Key.End or Key.Space)) return;
        _userScrollPending = true;
        if ((key is Key.PageUp or Key.Up or Key.Home) && _viewer.VerticalOffset > 0)
            Detach();
    }

    public void RecordScrollbarPointerDown()
    {
        _scrollbarPointerDown = true;
        _userScrollPending = true;
    }

    public void RecordScrollbarPointerUp() => _scrollbarPointerDown = false;

    public void OnScrollChanged(ScrollChangedEventArgs change)
    {
        var layoutChanged = change.ExtentHeightChange != 0
            || change.ViewportHeightChange != 0
            || change.ExtentWidthChange != 0
            || change.ViewportWidthChange != 0;
        if (layoutChanged)
        {
            if (IsAttached) QueueFollow();
            else QueueRestore();
            return;
        }

        if (_programmaticDepth > 0 || change.VerticalChange == 0) return;
        var userScroll = _userScrollPending || _scrollbarPointerDown
            || SmoothWheelScrollBehavior.IsUserScrollActive(_viewer);
        if (!userScroll) return;

        if (change.VerticalChange < 0) Detach();
        else if (IsNearAnchor()) SetAttached(true);

        if (!IsAttached) _readingAnchor = CaptureReadingAnchor();
        if (!_scrollbarPointerDown && !SmoothWheelScrollBehavior.IsUserScrollActive(_viewer))
            _userScrollPending = false;
    }

    public void CaptureBeforeLayoutChange()
    {
        if (!IsAttached && !_restoreQueued)
            _readingAnchor = CaptureReadingAnchor() ?? _readingAnchor;
    }

    public void RestoreAfterLayoutChange()
    {
        if (IsAttached) QueueFollow();
        else QueueRestore();
    }

    // WPF queues ScrollToEnd into the next layout pass. Request it during Show,
    // before the newly docked panel presents its first visible frame.
    public void RestoreOnShow()
    {
        if (IsAttached)
        {
            using (BeginProgrammaticScroll()) _viewer.ScrollToEnd();
        }
        else if (_readingAnchor is not null)
        {
            RestoreReadingAnchor(_readingAnchor);
        }
        RestoreAfterLayoutChange();
    }

    private bool IsNearAnchor() =>
        _viewer.ScrollableHeight - _viewer.VerticalOffset <= AttachThreshold;

    private void Detach()
    {
        if (!IsAttached) return;
        IsAttached = false;
        _readingAnchor = CaptureReadingAnchor();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetAttached(bool attached)
    {
        var changed = IsAttached != attached || HasUnseenContent;
        IsAttached = attached;
        if (attached)
        {
            HasUnseenContent = false;
            _readingAnchor = null;
        }
        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private ReadingAnchor? CaptureReadingAnchor()
    {
        if (!_viewer.IsLoaded) return null;
        var viewportTop = _viewer.Padding.Top;
        for (var i = 0; i < _items.Items.Count; i++)
        {
            if (_items.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;
            var top = container.TransformToAncestor(_viewer).Transform(new Point()).Y;
            if (top + container.ActualHeight > viewportTop)
                return new ReadingAnchor(_items.Items[i], top - viewportTop, _viewer.VerticalOffset);
        }
        return new ReadingAnchor(null, 0, _viewer.VerticalOffset);
    }

    private void QueueFollow()
    {
        if (_followQueued) return;
        _followQueued = true;
        var generation = _generation;
        _viewer.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (generation != _generation) return;
            _followQueued = false;
            if (!IsAttached) return;
            SmoothWheelScrollBehavior.Cancel(_viewer);
            using (BeginProgrammaticScroll()) _viewer.ScrollToEnd();
        });
    }

    private void QueueRestore()
    {
        if (_restoreQueued) return;
        _restoreQueued = true;
        var generation = _generation;
        _viewer.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (generation != _generation) return;
            _restoreQueued = false;
            if (IsAttached || _readingAnchor is null) return;
            RestoreReadingAnchor(_readingAnchor);
        });
    }

    private void RestoreReadingAnchor(ReadingAnchor anchor)
    {
        var offset = anchor.Offset;
        if (anchor.Item is not null)
        {
            var index = _items.Items.IndexOf(anchor.Item);
            if (index >= 0 && _items.ItemContainerGenerator.ContainerFromIndex(index)
                is FrameworkElement container)
            {
                var top = container.TransformToAncestor(_viewer).Transform(new Point()).Y;
                offset = _viewer.VerticalOffset + top - _viewer.Padding.Top - anchor.RelativeTop;
            }
        }
        offset = Math.Clamp(offset, 0, _viewer.ScrollableHeight);
        using (BeginProgrammaticScroll()) _viewer.ScrollToVerticalOffset(offset);
    }

    private IDisposable BeginProgrammaticScroll()
    {
        _programmaticDepth++;
        return new ProgrammaticScope(this);
    }

    private sealed class ProgrammaticScope(ScrollAnchorController owner) : IDisposable
    {
        public void Dispose() => owner._programmaticDepth--;
    }
}
