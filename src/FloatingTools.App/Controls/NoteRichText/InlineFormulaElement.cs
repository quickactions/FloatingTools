using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// One inline formula inside the rich text editor: the canonical LaTeX drawn with WpfMath,
/// always left to right. It reports its math baseline through TextBlock.BaselineOffset so
/// the line puts that baseline on the text baseline (WPF otherwise sits an embedded
/// element's bottom on it, raising fractions and binomials).
/// </summary>
public sealed class InlineFormulaElement : FrameworkElement
{
    private const double HorizontalPadding = 1.5;
    private const double VerticalPadding = 1;

    /// <summary>TeX scale relative to the body font size (measured to match Segoe UI).</summary>
    public const double ScaleRatio = 1.08;

    private FormattedText? _fallback;

    public InlineFormulaElement(string latex, InlineMathInput? input, double fontSize)
    {
        Latex = latex;
        Input = input;
        FontSize = fontSize;
        FlowDirection = FlowDirection.LeftToRight;
        Focusable = false;
        Rendered = InlineFormulaRendering.Render(latex, fontSize * ScaleRatio);
        Update();
    }

    /// <summary>Canonical LaTeX: what the saved text holds.</summary>
    public string Latex { get; }

    /// <summary>The user's original input when it was not the LaTeX (kept for later editing).</summary>
    public InlineMathInput? Input { get; }

    public double FontSize { get; private set; }
    public InlineFormulaRenderResult Rendered { get; private set; }
    public bool IsFallback => _fallback is not null;

    /// <summary>Distance from this element's top to the math baseline.</summary>
    public double BaselineFromTop => TextBlock.GetBaselineOffset(this);

    public bool IsHighlighted
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            InvalidateVisual();
        }
    }

    public static Brush HighlightBrush { get; } = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xB8, 0xBC, 0xC4)));
    private static readonly Brush FallbackBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xE0, 0x90, 0x00)));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>Draws the same formula for a new body font size.</summary>
    internal void Rescale(double fontSize)
    {
        if (fontSize == FontSize) return;
        FontSize = fontSize;
        Rendered = InlineFormulaRendering.Render(Latex, fontSize * ScaleRatio);
        _fallback = null;
        ClearValue(ToolTipProperty);
        Update();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void Update()
    {
        double baseline;
        if (Rendered.IsRendered)
        {
            baseline = Rendered.Baseline + VerticalPadding;
        }
        else
        {
            // Never lose the source: an unrenderable formula shows its LaTeX, as formula blocks do.
            _fallback = new FormattedText(Latex, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Cascadia Mono, Consolas"), FontSize * 0.9, Brushes.Black, 1.0);
            baseline = _fallback.Baseline + VerticalPadding;
            ToolTip = "Can't render this formula";
        }

        TextBlock.SetBaselineOffset(this, baseline);
        AutomationProperties.SetName(this, "Formula: " + (Input?.Input ?? Latex));
        AutomationProperties.SetHelpText(this, Latex);
    }

    private Size Content => _fallback is { } text
        ? new Size(text.WidthIncludingTrailingWhitespace, text.Height)
        : new Size(Rendered.Width, Rendered.Height);

    protected override Size MeasureOverride(Size availableSize) =>
        new(Content.Width + 2 * HorizontalPadding, Content.Height + 2 * VerticalPadding);

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(RenderSize);
        context.DrawRectangle(IsHighlighted ? HighlightBrush : Brushes.Transparent, null, bounds);
        var foreground = TextElement.GetForeground(this) ?? Brushes.Black;
        if (_fallback is { } text)
        {
            context.DrawRectangle(FallbackBrush, null, bounds);
            text.SetForegroundBrush(foreground);
            context.DrawText(text, new Point(HorizontalPadding, VerticalPadding));
            return;
        }

        context.PushTransform(new TranslateTransform(HorizontalPadding, VerticalPadding));
        context.DrawGeometry(foreground, null, Rendered.Geometry);
        context.Pop();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FormulaAutomationPeer(this);

    private sealed class FormulaAutomationPeer(InlineFormulaElement owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => "InlineFormula";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override bool IsContentElementCore() => true;
        protected override bool IsControlElementCore() => true;
    }
}
