using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using FloatingTools.App.Services;
using HoverPath = System.Windows.Shapes.Path;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>Draws a passive hover surface for the same English word selected by lookup.</summary>
public static class EnglishWordHoverBehavior
{
    private const string LayerName = "PART_WordHoverLayer";
    private const string HoverBrushKey = "FloatingToolsBrushSurfaceHover";
    private static readonly HashSet<HoverState> Active = [];

    internal readonly record struct PointerSnapshot(bool IsOver, Point Position, bool LeftPressed);

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool),
            typeof(EnglishWordHoverBehavior), new PropertyMetadata(false, OnEnabledChanged));

    public static readonly DependencyProperty IsSuppressedProperty =
        DependencyProperty.RegisterAttached("IsSuppressed", typeof(bool),
            typeof(EnglishWordHoverBehavior), new PropertyMetadata(false, OnSuppressedChanged));

    /// <summary>
    /// Raised on the TextBox (bubbling) when the highlighted word changes or goes away: the hover
    /// translation listens here, so it follows exactly the word the user sees highlighted.
    /// </summary>
    public static readonly RoutedEvent HoveredWordChangedEvent = EventManager.RegisterRoutedEvent(
        "HoveredWordChanged", RoutingStrategy.Bubble, typeof(EventHandler<HoveredWordChangedEventArgs>),
        typeof(EnglishWordHoverBehavior));

    public static void AddHoveredWordChangedHandler(DependencyObject element, EventHandler<HoveredWordChangedEventArgs> handler) =>
        (element as UIElement)?.AddHandler(HoveredWordChangedEvent, handler);

    public static void RemoveHoveredWordChangedHandler(DependencyObject element, EventHandler<HoveredWordChangedEventArgs> handler) =>
        (element as UIElement)?.RemoveHandler(HoveredWordChangedEvent, handler);

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("State", typeof(HoverState),
            typeof(EnglishWordHoverBehavior));

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    public static bool GetIsSuppressed(DependencyObject element) =>
        (bool)element.GetValue(IsSuppressedProperty);

    public static void SetIsSuppressed(DependencyObject element, bool value) =>
        element.SetValue(IsSuppressedProperty, value);

    internal static void ClearIn(DependencyObject root)
    {
        foreach (var state in Active.ToArray())
        {
            if (IsDescendantOf(state.TextBox, root)) state.ClearAndReevaluate();
        }
    }

    // These accessors also let runtime tests exercise the exact production path
    // without fabricating OS pointer input or changing the user's selection.
    internal static void UpdateAt(TextBox textBox, Point point, bool leftPressed = false) =>
        (textBox.GetValue(StateProperty) as HoverState)?.Update(point, leftPressed);

    internal static EnglishWordSelection? GetCurrentRange(TextBox textBox) =>
        (textBox.GetValue(StateProperty) as HoverState)?.Range;

    internal static int GetGeometryBuildCount(TextBox textBox) =>
        (textBox.GetValue(StateProperty) as HoverState)?.GeometryBuildCount ?? 0;

    internal static void Clear(TextBox textBox) =>
        (textBox.GetValue(StateProperty) as HoverState)?.Clear();

    internal static void SetPointerProbe(TextBox textBox, Func<PointerSnapshot>? probe) =>
        (textBox.GetValue(StateProperty) as HoverState)?.SetPointerProbe(probe);

    private static void OnEnabledChanged(DependencyObject element,
        DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox textBox) return;
        if (e.NewValue is true)
        {
            if (textBox.GetValue(StateProperty) is HoverState) return;
            var state = new HoverState(textBox);
            textBox.SetValue(StateProperty, state);
            state.Attach();
        }
        else if (textBox.GetValue(StateProperty) is HoverState state)
        {
            state.Detach();
            textBox.ClearValue(StateProperty);
        }
    }

    private static void OnSuppressedChanged(DependencyObject element,
        DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBox textBox
            || textBox.GetValue(StateProperty) is not HoverState state) return;
        if (e.NewValue is true) state.ClearAndCancel();
        else state.ScheduleReevaluation();
    }

    private static bool IsDescendantOf(DependencyObject child, DependencyObject root)
    {
        for (DependencyObject? current = child; current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, root)) return true;
        }
        return false;
    }

    private sealed class HoverState(TextBox textBox)
    {
        private Canvas? _layer;
        private HoverPath? _path;
        private bool _inputAttached;
        private DispatcherOperation? _reevaluation;
        private Func<PointerSnapshot>? _pointerProbe;

        internal TextBox TextBox { get; } = textBox;
        internal EnglishWordSelection? Range { get; private set; }
        internal int GeometryBuildCount { get; private set; }

        internal void Attach()
        {
            TextBox.Loaded += OnLoaded;
            TextBox.Unloaded += OnUnloaded;
            AttachInput();
        }

        internal void Detach()
        {
            TextBox.Loaded -= OnLoaded;
            TextBox.Unloaded -= OnUnloaded;
            DetachInput();
            ClearAndCancel();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachInput();
            ScheduleReevaluation();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ClearAndCancel();
            DetachInput();
            _layer = null;
            _path = null;
        }

        private void AttachInput()
        {
            if (_inputAttached) return;
            _inputAttached = true;
            TextBox.MouseMove += OnMouseMove;
            TextBox.MouseEnter += OnMouseEnter;
            TextBox.MouseLeave += OnMouseLeave;
            TextBox.PreviewMouseLeftButtonDown += OnMouseDown;
            TextBox.PreviewMouseLeftButtonUp += OnMouseUp;
            TextBox.TextChanged += OnTextChanged;
            TextBox.SizeChanged += OnSizeChanged;
            TextBox.IsVisibleChanged += OnVisibleChanged;
            TextBox.DataContextChanged += OnDataContextChanged;
            TextBox.SelectionChanged += OnSelectionChanged;
        }

        private void DetachInput()
        {
            if (!_inputAttached) return;
            _inputAttached = false;
            TextBox.MouseMove -= OnMouseMove;
            TextBox.MouseEnter -= OnMouseEnter;
            TextBox.MouseLeave -= OnMouseLeave;
            TextBox.PreviewMouseLeftButtonDown -= OnMouseDown;
            TextBox.PreviewMouseLeftButtonUp -= OnMouseUp;
            TextBox.TextChanged -= OnTextChanged;
            TextBox.SizeChanged -= OnSizeChanged;
            TextBox.IsVisibleChanged -= OnVisibleChanged;
            TextBox.DataContextChanged -= OnDataContextChanged;
            TextBox.SelectionChanged -= OnSelectionChanged;
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            CancelReevaluation();
            Update(e.GetPosition(TextBox), e.LeftButton == MouseButtonState.Pressed);
        }

        private void OnMouseEnter(object sender, MouseEventArgs e) =>
            Update(e.GetPosition(TextBox), e.LeftButton == MouseButtonState.Pressed);

        private void OnMouseLeave(object sender, MouseEventArgs e) => ClearAndCancel();
        private void OnMouseDown(object sender, MouseButtonEventArgs e) => ClearAndCancel();
        private void OnMouseUp(object sender, MouseButtonEventArgs e) => ScheduleReevaluation();
        private void OnTextChanged(object sender, TextChangedEventArgs e) => ClearAndReevaluate();
        private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ClearAndReevaluate();
        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
            ClearAndReevaluate();

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) ClearAndCancel();
            else ScheduleReevaluation();
        }

        private void OnSelectionChanged(object sender, RoutedEventArgs e)
        {
            if (Range is { } range && SelectionOverlaps(range)) Clear();
            ScheduleReevaluation();
        }

        internal void SetPointerProbe(Func<PointerSnapshot>? probe) => _pointerProbe = probe;

        internal void ClearAndReevaluate()
        {
            Clear();
            ScheduleReevaluation();
        }

        internal void ClearAndCancel()
        {
            CancelReevaluation();
            Clear();
        }

        internal void ScheduleReevaluation()
        {
            if (!_inputAttached || !TextBox.IsLoaded || !TextBox.IsVisible
                || _reevaluation?.Status == DispatcherOperationStatus.Pending) return;

            _reevaluation = TextBox.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                (Action)(() =>
                {
                    _reevaluation = null;
                    if (!_inputAttached || !GetIsEnabled(TextBox) || !TextBox.IsVisible) return;
                    var pointer = _pointerProbe?.Invoke()
                        ?? new PointerSnapshot(TextBox.IsMouseOver, Mouse.GetPosition(TextBox),
                            Mouse.LeftButton == MouseButtonState.Pressed);
                    if (pointer.IsOver) Update(pointer.Position, pointer.LeftPressed);
                }));
        }

        private void CancelReevaluation()
        {
            if (_reevaluation?.Status == DispatcherOperationStatus.Pending)
                _reevaluation.Abort();
            _reevaluation = null;
        }

        internal void Update(Point point, bool leftPressed)
        {
            if (leftPressed || GetIsSuppressed(TextBox) || !TextBox.IsVisible
                || !EnglishWordHitTest.TryResolve(TextBox, point, out var selection)
                || SelectionOverlaps(selection))
            {
                Clear();
                return;
            }

            if (Range is { } current && current.Start == selection.Start
                && current.Length == selection.Length && _path is not null)
                return;

            Clear();
            TextBox.ApplyTemplate();
            _layer = TextBox.Template.FindName(LayerName, TextBox) as Canvas;
            if (_layer is null) return;

            var geometry = BuildGeometry(TextBox, selection);
            if (geometry.Children.Count == 0) return;
            _path = new HoverPath { Data = geometry, IsHitTestVisible = false };
            _path.SetResourceReference(Shape.FillProperty, HoverBrushKey);
            _layer.Children.Add(_path);
            Range = selection;
            GeometryBuildCount++;
            Active.Add(this);
            TextBox.RaiseEvent(new HoveredWordChangedEventArgs(HoveredWordChangedEvent, TextBox, selection));
        }

        private bool SelectionOverlaps(EnglishWordSelection range) =>
            TextBox.SelectionLength > 0
            && TextBox.SelectionStart < range.Start + range.Length
            && range.Start < TextBox.SelectionStart + TextBox.SelectionLength;

        internal void Clear()
        {
            var hadWord = Range is not null;
            _layer?.Children.Clear();
            _path = null;
            Range = null;
            Active.Remove(this);
            if (hadWord) TextBox.RaiseEvent(new HoveredWordChangedEventArgs(HoveredWordChangedEvent, TextBox, null));
        }
    }

    internal static GeometryGroup BuildGeometry(TextBox textBox, EnglishWordSelection selection)
    {
        var lines = new List<LineBounds>();
        for (var index = selection.Start; index < selection.Start + selection.Length; index++)
        {
            var leading = textBox.GetRectFromCharacterIndex(index);
            var trailing = textBox.GetRectFromCharacterIndex(index, trailingEdge: true);
            if (leading.IsEmpty || trailing.IsEmpty) continue;
            if (!double.IsFinite(leading.Top) || !double.IsFinite(trailing.Left)) continue;

            var left = Math.Min(leading.Left, trailing.Left);
            var right = Math.Max(leading.Left, trailing.Left);
            var height = Math.Max(leading.Height, trailing.Height);
            if (right <= left || height <= 0) continue;

            var line = lines.FirstOrDefault(candidate => Math.Abs(candidate.Top - leading.Top) <= 0.5);
            if (line is null) lines.Add(new LineBounds(left, right, leading.Top, height));
            else
            {
                line.Left = Math.Min(line.Left, left);
                line.Right = Math.Max(line.Right, right);
                line.Height = Math.Max(line.Height, height);
            }
        }

        var geometry = new GeometryGroup();
        foreach (var line in lines)
        {
            var left = Math.Max(0, line.Left - 2);
            var right = Math.Min(textBox.ActualWidth, line.Right + 2);
            if (right > left)
                geometry.Children.Add(new RectangleGeometry(
                    new Rect(left, line.Top, right - left, line.Height), 3, 3));
        }
        return geometry;
    }

    private sealed class LineBounds(double left, double right, double top, double height)
    {
        internal double Left = left;
        internal double Right = right;
        internal double Top = top;
        internal double Height = height;
    }
}

/// <summary>The highlighted word of <see cref="TextBox"/> (null: none any more).</summary>
public sealed class HoveredWordChangedEventArgs(RoutedEvent routedEvent, TextBox textBox, EnglishWordSelection? word)
    : RoutedEventArgs(routedEvent, textBox)
{
    public TextBox TextBox { get; } = textBox;

    public EnglishWordSelection? Word { get; } = word;
}
