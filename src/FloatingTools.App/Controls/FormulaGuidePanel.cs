using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.App.Controls;

/// <summary>
/// The formula shortcuts guide (<see cref="FormulaGuide"/>) as a card of Notes paper: what to
/// type, and next to it the formula the converter makes of it, drawn by the Notes renderer.
/// Built the first time it is shown, so Settings opens as fast as before.
/// </summary>
public sealed class FormulaGuidePanel : Border
{
    private const double FormulaFontSize = 14;
    private bool _built;

    public FormulaGuidePanel()
    {
        FlowDirection = FlowDirection.RightToLeft; // a Hebrew guide, whatever the interface language
        Padding = new Thickness(12, 10, 12, 12);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        SetResourceReference(BackgroundProperty, "NotesPaperBackground");
        SetResourceReference(BorderBrushProperty, "NotesPaperBorder");
        AutomationProperties.SetName(this, "Formula shortcuts guide");
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) EnsureBuilt();
        };
    }

    /// <summary>The examples shown: what is typed, and the formula made of it.</summary>
    internal IReadOnlyList<(string Typed, InlineFormulaElement Formula)> Examples { get; private set; } = [];

    /// <summary>Builds the content now (it is otherwise built when first shown).</summary>
    internal void EnsureBuilt()
    {
        if (_built) return;
        _built = true;
        var examples = new List<(string, InlineFormulaElement)>();
        var content = new StackPanel();
        content.Children.Add(Text(FormulaGuide.Title, 15, FontWeights.SemiBold, muted: false, new Thickness(0, 0, 0, 4)));
        content.Children.Add(Text(FormulaGuide.Intro, 12.5, FontWeights.Normal, muted: false, new Thickness(0, 0, 0, 2)));

        foreach (var section in FormulaGuide.Sections)
        {
            content.Children.Add(Heading(section.Title));
            foreach (var typed in section.Examples)
            {
                if (ShorthandMathInterpreter.Default.Interpret(typed) is not { } interpretation) continue;
                var formula = new InlineFormulaElement(interpretation.Latex, null, FormulaFontSize);
                examples.Add((typed, formula));
                content.Children.Add(Example(typed, formula));
            }
        }

        content.Children.Add(Heading("כללים"));
        foreach (var rule in FormulaGuide.Rules) content.Children.Add(Bullet(rule));
        content.Children.Add(Heading(FormulaGuide.UndoTitle));
        foreach (var rule in FormulaGuide.Undo) content.Children.Add(Bullet(rule));
        content.Children.Add(Heading(FormulaGuide.NothingTitle));
        content.Children.Add(Text(FormulaGuide.NothingIntro, 12.5, FontWeights.Normal, muted: false, new Thickness(0, 0, 0, 3)));
        content.Children.Add(Typed(string.Join("   ", FormulaGuide.LeftAlone), new Thickness(0, 0, 0, 4)));
        foreach (var rule in FormulaGuide.NothingRules) content.Children.Add(Bullet(rule));
        content.Children.Add(Heading(FormulaGuide.AliasesTitle));
        content.Children.Add(Text(FormulaGuide.Aliases, 12.5, FontWeights.Normal, muted: false, default));
        content.Children.Add(Heading(FormulaGuide.AiTitle));
        content.Children.Add(Text(FormulaGuide.Ai, 12.5, FontWeights.Normal, muted: false, default));
        Examples = examples;
        Child = content;
    }

    private static TextBlock Heading(string title) => Text(title, 13, FontWeights.SemiBold, muted: false, new Thickness(0, 12, 0, 4));

    private static TextBlock Text(string text, double size, FontWeight weight, bool muted, Thickness margin)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = size * 1.45 };
        block.SetResourceReference(TextBlock.ForegroundProperty, muted ? "NotesPaperMutedInk" : "NotesPaperInk");
        return block;
    }

    private static TextBlock Bullet(string text)
    {
        var block = Text(string.Empty, 12.5, FontWeights.Normal, muted: false, new Thickness(0, 0, 0, 4));
        block.Inlines.Add(new Run("•  "));
        block.Inlines.Add(new Run(text));
        return block;
    }

    // What is typed: as typed, in the direction typing gives it.
    private static TextBlock Typed(string typed, Thickness margin)
    {
        var block = Text(typed, 12.5, FontWeights.Normal, muted: true, margin);
        block.FontFamily = new FontFamily("Segoe UI, Consolas");
        return block;
    }

    private static FrameworkElement Example(string typed, InlineFormulaElement formula)
    {
        var row = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
        row.Children.Add(Typed(typed, default));
        // A wide formula is shown whole, smaller: never cut, never a sideways scroll.
        var drawn = new Viewbox
        {
            Child = formula,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 0),
            MaxHeight = 60,
        };
        TextElement.SetForeground(drawn, (Brush?)Application.Current?.TryFindResource("NotesPaperInk") ?? Brushes.Black);
        row.Children.Add(drawn);
        AutomationProperties.SetName(row, typed);
        return row;
    }
}
