using System.Windows;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Controls;

/// <summary>
/// Draws a formula's frozen vector drawing. Rendering happens during measure, so any
/// number of source changes before the next layout pass cost one render; the latest
/// source, syntax, and result are cached and nothing is rendered again until they change.
/// </summary>
public sealed class FormulaView : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(string), typeof(FormulaView),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender, OnFormulaChanged));

    public static readonly DependencyProperty SyntaxProperty = DependencyProperty.Register(
        nameof(Syntax), typeof(string), typeof(FormulaView),
        new FrameworkPropertyMetadata(FormulaNoteBlock.LatexSyntax, FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender, OnFormulaChanged));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(FormulaView),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender, OnFormulaChanged));

    /// <summary>Live previews keep the last drawing that rendered while the source is invalid.</summary>
    public static readonly DependencyProperty KeepsLastRenderedProperty = DependencyProperty.Register(
        nameof(KeepsLastRendered), typeof(bool), typeof(FormulaView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure, OnFormulaChanged));

    private static readonly DependencyPropertyKey HasRenderErrorKey = DependencyProperty.RegisterReadOnly(
        nameof(HasRenderError), typeof(bool), typeof(FormulaView), new PropertyMetadata(false));

    public static readonly DependencyProperty HasRenderErrorProperty = HasRenderErrorKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsShowingStaleKey = DependencyProperty.RegisterReadOnly(
        nameof(IsShowingStale), typeof(bool), typeof(FormulaView), new PropertyMetadata(false));

    public static readonly DependencyProperty IsShowingStaleProperty = IsShowingStaleKey.DependencyProperty;

    private static readonly DependencyPropertyKey RenderMessageKey = DependencyProperty.RegisterReadOnly(
        nameof(RenderMessage), typeof(string), typeof(FormulaView), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RenderMessageProperty = RenderMessageKey.DependencyProperty;

    private bool _isDirty = true;
    private FormulaRenderResult? _result;
    private FormulaRenderResult? _lastRendered;

    public FormulaView()
    {
        FlowDirection = FlowDirection.LeftToRight;
        SnapsToDevicePixels = true;
    }

    /// <summary>The renderer for this view; the shared WpfMath renderer by default.</summary>
    internal IFormulaRenderer Renderer { get; set; } = FormulaRendering.Default;

    /// <summary>Number of renders performed; used to verify caching and coalescing.</summary>
    internal int RenderCount { get; private set; }

    public string Source
    {
        get => (string)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string Syntax
    {
        get => (string)GetValue(SyntaxProperty);
        set => SetValue(SyntaxProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public bool KeepsLastRendered
    {
        get => (bool)GetValue(KeepsLastRenderedProperty);
        set => SetValue(KeepsLastRenderedProperty, value);
    }

    public bool HasRenderError => (bool)GetValue(HasRenderErrorProperty);

    public bool IsShowingStale => (bool)GetValue(IsShowingStaleProperty);

    /// <summary>A short, user-facing state such as "Can't render this formula".</summary>
    public string RenderMessage => (string)GetValue(RenderMessageProperty);

    /// <summary>The current result, rendering first if the source changed.</summary>
    internal FormulaRenderResult Result
    {
        get
        {
            EnsureRendered();
            return _result!;
        }
    }

    private FormulaRenderResult? Shown => _result is { IsRendered: true }
        ? _result
        : KeepsLastRendered ? _lastRendered : null;

    private static void OnFormulaChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        // Resource lookups can swap in another brush instance of the same color;
        // only a visible change re-renders.
        if (e.OldValue is SolidColorBrush before && e.NewValue is SolidColorBrush after
            && before.Color == after.Color && before.Opacity.Equals(after.Opacity))
        {
            return;
        }

        ((FormulaView)element)._isDirty = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureRendered();
        return Shown is { } shown ? shown.Size : new Size(0, 0);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (Shown?.Drawing is { } drawing) drawingContext.DrawDrawing(drawing);
    }

    private void EnsureRendered()
    {
        if (!_isDirty && _result is not null) return;
        _isDirty = false;
        RenderCount++;
        _result = Renderer.Render(Source ?? string.Empty, Syntax ?? FormulaNoteBlock.LatexSyntax, Foreground ?? Brushes.Black);
        if (_result.IsRendered) _lastRendered = _result;
        else if (_result.Status is FormulaRenderStatus.Empty or FormulaRenderStatus.UnsupportedSyntax) _lastRendered = null;

        SetValue(HasRenderErrorKey, _result.Status is FormulaRenderStatus.Invalid or FormulaRenderStatus.UnsupportedSyntax);
        SetValue(IsShowingStaleKey, !_result.IsRendered && Shown is not null);
        SetValue(RenderMessageKey, _result.Message);
    }
}
