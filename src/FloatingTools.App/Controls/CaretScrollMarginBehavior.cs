using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace FloatingTools.App.Controls;

public static class CaretScrollMarginBehavior
{
    public const double DefaultTopMargin = 8;
    public const double DefaultBottomMargin = 24;

    public static readonly DependencyProperty IsSuspendedProperty =
        DependencyProperty.RegisterAttached("IsSuspended", typeof(bool),
            typeof(CaretScrollMarginBehavior), new PropertyMetadata(false));

    public static void SetIsSuspended(DependencyObject element, bool value) =>
        element.SetValue(IsSuspendedProperty, value);

    public static bool GetIsSuspended(DependencyObject element) =>
        (bool)element.GetValue(IsSuspendedProperty);

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(CaretScrollMarginBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty TopMarginProperty =
        DependencyProperty.RegisterAttached(
            "TopMargin",
            typeof(double),
            typeof(CaretScrollMarginBehavior),
            new PropertyMetadata(DefaultTopMargin));

    public static readonly DependencyProperty BottomMarginProperty =
        DependencyProperty.RegisterAttached(
            "BottomMargin",
            typeof(double),
            typeof(CaretScrollMarginBehavior),
            new PropertyMetadata(DefaultBottomMargin));

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static void SetTopMargin(DependencyObject element, double value) =>
        element.SetValue(TopMarginProperty, value);

    public static double GetTopMargin(DependencyObject element) =>
        (double)element.GetValue(TopMarginProperty);

    public static void SetBottomMargin(DependencyObject element, double value) =>
        element.SetValue(BottomMarginProperty, value);

    public static double GetBottomMargin(DependencyObject element) =>
        (double)element.GetValue(BottomMarginProperty);

    public static double? CalculateOffset(
        double rectTop,
        double rectBottom,
        double viewportTop,
        double viewportHeight,
        double scrollableHeight,
        double topMargin,
        double bottomMargin)
    {
        if (!AreFinite(rectTop, rectBottom, viewportTop, viewportHeight,
                scrollableHeight, topMargin, bottomMargin)
            || rectBottom < rectTop
            || viewportHeight <= 0)
        {
            return null;
        }

        topMargin = Math.Max(0, topMargin);
        bottomMargin = Math.Max(0, bottomMargin);
        if (rectBottom - rectTop > viewportHeight - topMargin - bottomMargin)
        {
            return null;
        }

        var comfortableTop = viewportTop + topMargin;
        var comfortableBottom = viewportTop + viewportHeight - bottomMargin;
        if (rectTop >= comfortableTop && rectBottom <= comfortableBottom)
        {
            return null;
        }

        var requestedOffset = rectBottom > comfortableBottom
            ? rectBottom + bottomMargin - viewportHeight
            : rectTop - topMargin;
        return Math.Clamp(requestedOffset, 0, Math.Max(0, scrollableHeight));
    }

    private static void OnIsEnabledChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs e)
    {
        if (dependencyObject is not FrameworkElement element)
        {
            return;
        }

        if (e.NewValue is true)
        {
            element.AddHandler(
                FrameworkElement.RequestBringIntoViewEvent,
                new RequestBringIntoViewEventHandler(OnRequestBringIntoView),
                true);
            element.AddHandler(
                UIElement.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OnPreviewMouseDown),
                true);
            element.AddHandler(
                Mouse.LostMouseCaptureEvent,
                new MouseEventHandler(OnLostMouseCapture),
                true);
        }
        else
        {
            element.RemoveHandler(
                FrameworkElement.RequestBringIntoViewEvent,
                new RequestBringIntoViewEventHandler(OnRequestBringIntoView));
            element.RemoveHandler(
                UIElement.PreviewMouseDownEvent,
                new MouseButtonEventHandler(OnPreviewMouseDown));
            element.RemoveHandler(
                Mouse.LostMouseCaptureEvent,
                new MouseEventHandler(OnLostMouseCapture));
            Presses.Remove(element);
        }
    }

    // A TextBox anchors its selection on mouse down and, while it holds the mouse
    // capture, extends the selection to whatever character is under the pointer
    // whenever layout moves. Moving the page for the caret during a click therefore
    // turns the click into a selection from the clicked character to the text that
    // scrolled under the still pointer, and each extension asks for the next caret
    // scroll. The caret reveal of a click waits until the TextBox releases the mouse;
    // a press that moves past the system drag distance is a drag and scrolls at once.
    internal static Func<IInputElement, Point> PointerPosition { get; set; } =
        relativeTo => Mouse.GetPosition(relativeTo);

    private static readonly ConditionalWeakTable<FrameworkElement, EditorPress> Presses = new();

    private sealed class EditorPress
    {
        public required TextBoxBase Editor { get; init; }
        public required Point Start { get; init; }
        public bool IsDrag { get; set; }
        public FrameworkElement? PendingTarget { get; set; }
        public Rect PendingRect { get; set; }
    }

    private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement content)
        {
            return;
        }

        Presses.Remove(content);
        if (e.ChangedButton != MouseButton.Left
            || FindAncestor<TextBoxBase>(e.OriginalSource as DependencyObject) is not { } editor
            || FindNamedAncestor<ItemsControl>(editor, "NoteBlocksItemsControl") is null
            || FindAncestor<ScrollViewer>(content) is not { } scrollViewer)
        {
            return;
        }

        Presses.Add(content, new EditorPress
        {
            Editor = editor,
            Start = PointerPosition(scrollViewer),
        });
    }

    private static void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement content
            || !Presses.TryGetValue(content, out var press)
            || !ReferenceEquals(e.OriginalSource, press.Editor))
        {
            return;
        }

        Presses.Remove(content);
        if (press.PendingTarget is { IsLoaded: true } target)
        {
            target.BringIntoView(press.PendingRect);
        }
    }

    private static bool DefersForClick(
        FrameworkElement content,
        TextBoxBase editor,
        ScrollViewer scrollViewer,
        RequestBringIntoViewEventArgs e)
    {
        if (!Presses.TryGetValue(content, out var press))
        {
            return false;
        }

        if (!ReferenceEquals(press.Editor, editor) || !editor.IsMouseCaptured)
        {
            press.PendingTarget = null;
            return false;
        }

        if (!press.IsDrag)
        {
            var moved = PointerPosition(scrollViewer) - press.Start;
            press.IsDrag = Math.Abs(moved.X) >= SystemParameters.MinimumHorizontalDragDistance
                || Math.Abs(moved.Y) >= SystemParameters.MinimumVerticalDragDistance;
        }

        if (press.IsDrag || e.TargetObject is not FrameworkElement target)
        {
            press.PendingTarget = null;
            return false;
        }

        press.PendingTarget = target;
        press.PendingRect = e.TargetRect;
        return true;
    }

    private static void OnRequestBringIntoView(
        object sender,
        RequestBringIntoViewEventArgs e)
    {
        if (sender is DependencyObject element && GetIsSuspended(element))
        {
            e.Handled = true;
            return;
        }

        if (sender is FrameworkElement page && !e.Handled && IsOnScreenEditorFocusRequest(page, e))
        {
            e.Handled = true;
            return;
        }

        if (sender is not FrameworkElement content
            || e.Handled
            || e.TargetObject is not Visual target
            || FindAncestor<TextBoxBase>(e.TargetObject) is not { } editor
            || FindNamedAncestor<ItemsControl>(editor, "NoteBlocksItemsControl") is null
            || FindAncestor<ScrollViewer>(content) is not { } scrollViewer
            || e.TargetRect.IsEmpty
            || !AreFinite(e.TargetRect.Top, e.TargetRect.Bottom))
        {
            return;
        }

        Rect requestedRect;
        try
        {
            requestedRect = target.TransformToAncestor(content)
                .TransformBounds(e.TargetRect);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var lineHeight = editor.FontFamily.LineSpacing * editor.FontSize;

        var topMargin = Math.Max(0, GetTopMargin(content));
        var bottomMargin = Math.Max(0, GetBottomMargin(content));
        if (requestedRect.Height <= 0
            || requestedRect.Height > (lineHeight * 1.5) + 1
            || requestedRect.Height > scrollViewer.ViewportHeight - topMargin - bottomMargin)
        {
            return;
        }

        var offset = CalculateOffset(
            requestedRect.Top,
            requestedRect.Bottom,
            scrollViewer.VerticalOffset,
            scrollViewer.ViewportHeight,
            scrollViewer.ScrollableHeight,
            topMargin,
            bottomMargin);
        if (offset is { } requestedOffset
            && Math.Abs(requestedOffset - scrollViewer.VerticalOffset) > 0.01
            && !DefersForClick(content, editor, scrollViewer, e))
        {
            scrollViewer.ScrollToVerticalOffset(requestedOffset);
        }

        e.Handled = true;
    }

    // Focusing a note editor asks to bring the whole editor into view. A mouse press
    // focuses the editor before the TextBox anchors its selection and captures the
    // pointer, so scrolling the page here moves text under the still-pressed pointer
    // and the click becomes a drag selection. An editor already on screen stays put;
    // caret-sized requests keep the caret comfortable.
    private static bool IsOnScreenEditorFocusRequest(
        FrameworkElement content,
        RequestBringIntoViewEventArgs e)
    {
        if (!e.TargetRect.IsEmpty
            || e.TargetObject is not TextBoxBase editor
            || FindNamedAncestor<ItemsControl>(editor, "NoteBlocksItemsControl") is null
            || FindAncestor<ScrollViewer>(content) is not { } scrollViewer)
        {
            return false;
        }

        Rect bounds;
        try
        {
            bounds = editor.TransformToAncestor(scrollViewer)
                .TransformBounds(new Rect(editor.RenderSize));
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        return bounds.Bottom > 0 && bounds.Top < scrollViewer.ViewportHeight;
    }

    private static T? FindAncestor<T>(DependencyObject? current)
        where T : DependencyObject
    {
        for (; current is not null; current = GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }

        return null;
    }

    private static T? FindNamedAncestor<T>(DependencyObject? current, string name)
        where T : FrameworkElement
    {
        for (; current is not null; current = GetParent(current))
        {
            if (current is T match && match.Name == name)
            {
                return match;
            }
        }

        return null;
    }

    private static DependencyObject? GetParent(DependencyObject current)
    {
        if (current is FrameworkContentElement contentElement)
        {
            return contentElement.Parent;
        }

        if (current is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            return VisualTreeHelper.GetParent(current);
        }

        return LogicalTreeHelper.GetParent(current);
    }

    private static bool AreFinite(params double[] values) =>
        values.All(double.IsFinite);
}
