using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;
using FloatingTools.App.Notes.MathInput;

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

    /// <summary>The saved formula this element shows (and keeps while the Inspector edits it).</summary>
    public InlineFormulaSpan Span => new(Latex, Input);

    public double FontSize { get; private set; }
    public InlineFormulaRenderResult Rendered { get; private set; }
    public bool IsFallback => _fallback is not null;

    /// <summary>Distance from this element's top to the math baseline.</summary>
    public double BaselineFromTop => TextBlock.GetBaselineOffset(this);

    /// <summary>
    /// Inside the editor's selection. RichTextBox paints the selection itself, so this is
    /// state only: a second fill here would make formulas darker than the selected prose.
    /// </summary>
    public bool IsHighlighted { get; set; }

    /// <summary>
    /// The formula the Formula Inspector is editing: a subtle outline drawn inside the
    /// formula's own bounds, so the line never reflows. Distinct from a range selection.
    /// </summary>
    public bool IsActive
    {
        get;
        internal set
        {
            if (field == value) return;
            field = value;
            InvalidateVisual();
        }
    }

    private static readonly Brush FallbackBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xE0, 0x90, 0x00)));
    private static readonly Pen ActivePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0x60, 0x7F, 0x9F))), 1));

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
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
        context.DrawRectangle(Brushes.Transparent, null, bounds); // hit-testable everywhere
        var foreground = TextElement.GetForeground(this) ?? Brushes.Black;
        if (_fallback is { } text)
        {
            context.DrawRectangle(FallbackBrush, null, bounds);
            text.SetForegroundBrush(foreground);
            context.DrawText(text, new Point(HorizontalPadding, VerticalPadding));
        }
        else
        {
            context.PushTransform(new TranslateTransform(HorizontalPadding, VerticalPadding));
            context.DrawGeometry(foreground, null, Rendered.Geometry);
            context.Pop();
        }

        if (IsActive && bounds.Width > 1 && bounds.Height > 1)
            context.DrawRoundedRectangle(null, ActivePen, new Rect(0.5, 0.5, bounds.Width - 1, bounds.Height - 1), 2, 2);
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
