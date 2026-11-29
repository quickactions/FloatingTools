using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Notes.MathInput;
using FloatingTools.App.Services;

namespace FloatingTools.App.Controls;

/// <summary>
/// The formula shortcuts guide (<see cref="FormulaGuide"/>) as a card of Notes paper: what to
/// type, and next to it the formula the converter makes of it, drawn by the Notes renderer.
/// A compact Hebrew | English switch in its header shows the guide in either language without
/// touching the app's language: Hebrew reads right to left, English left to right, and the
/// formulas always keep their own (left-to-right) reading direction. Each language is built
/// the first time it is shown, so Settings opens as fast as before.
/// </summary>
public sealed class FormulaGuidePanel : Border
{
    public static readonly DependencyProperty GuideLanguageProperty =
        DependencyProperty.Register(nameof(GuideLanguage), typeof(ApplicationDisplayLanguage), typeof(FormulaGuidePanel),
            new PropertyMetadata(ApplicationDisplayLanguage.English, (panel, _) => ((FormulaGuidePanel)panel).ShowLanguage()));

    private const double FormulaFontSize = 14;
    private static readonly ControlTemplate SwitchTemplate = (ControlTemplate)XamlReader.Parse("""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="Transparent" BorderThickness="1"
                  CornerRadius="4" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True">
              <Setter TargetName="Chrome" Property="Background" Value="{DynamicResource NotesPaperControlHover}" />
            </Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True">
              <Setter TargetName="Chrome" Property="BorderBrush" Value="{DynamicResource NotesPaperAccent}" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);

    private readonly Dictionary<ApplicationDisplayLanguage, (FrameworkElement Body, List<(string, InlineFormulaElement)> Examples)> _built = [];
    private readonly ContentControl _body = new() { Focusable = false, IsTabStop = false };
    private readonly TextBlock _title;
    private readonly StackPanel _switch;
    private bool _ready;

    public FormulaGuidePanel()
    {
        Padding = new Thickness(12, 10, 12, 12);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        SetResourceReference(BackgroundProperty, "NotesPaperBackground");
        SetResourceReference(BorderBrushProperty, "NotesPaperBorder");
        AutomationProperties.SetName(this, "Formula shortcuts guide");
        _title = Text(string.Empty, 15, FontWeights.SemiBold, muted: false, new Thickness(0, 0, 8, 4));
        _title.VerticalAlignment = VerticalAlignment.Center;
        HebrewButton = SwitchButton(ApplicationDisplayLanguage.Hebrew);
        EnglishButton = SwitchButton(ApplicationDisplayLanguage.English);
        _switch = new StackPanel { Orientation = Orientation.Horizontal, Children = { HebrewButton, EnglishButton } };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) EnsureBuilt();
        };
    }

    /// <summary>The language the guide is shown in (the view sets the app's language each time it opens the guide).</summary>
    public ApplicationDisplayLanguage GuideLanguage
    {
        get => (ApplicationDisplayLanguage)GetValue(GuideLanguageProperty);
        set => SetValue(GuideLanguageProperty, value);
    }

    internal FormulaGuideContent Content => FormulaGuide.For(GuideLanguage);

    internal Button HebrewButton { get; }

    internal Button EnglishButton { get; }

    internal TextBlock TitleText => _title;

    /// <summary>The examples shown in the current language: what is typed, and the formula made of it.</summary>
    internal IReadOnlyList<(string Typed, InlineFormulaElement Formula)> Examples =>
        _built.TryGetValue(GuideLanguage, out var built) ? built.Examples : [];

    /// <summary>Builds the shown language now (it is otherwise built when first shown).</summary>
    internal void EnsureBuilt()
    {
        if (!_ready)
        {
            _ready = true;
            var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 2) };
            var segmented = new Border
            {
                Child = _switch, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            };
            segmented.SetResourceReference(BorderBrushProperty, "NotesPaperBorder");
            DockPanel.SetDock(segmented, Dock.Right);
            header.Children.Add(segmented);
            header.Children.Add(_title);
            Child = new StackPanel { Children = { header, _body } };
        }

        ShowLanguage();
    }

    private void ShowLanguage()
    {
        if (!_ready) return;
        var content = Content;
        FlowDirection = content.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _title.Text = content.Title;
        AutomationProperties.SetName(_switch, content.SwitchLabel);
        foreach (var (button, language) in new[] { (HebrewButton, ApplicationDisplayLanguage.Hebrew), (EnglishButton, ApplicationDisplayLanguage.English) })
        {
            var active = language == content.Language;
            button.SetResourceReference(Control.BackgroundProperty, active ? "NotesPaperControlActive" : "NotesPaperBackground");
            button.SetResourceReference(Control.ForegroundProperty, active ? "NotesPaperControlActiveInk" : "NotesPaperMutedInk");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? "selected" : string.Empty);
        }

        if (!_built.TryGetValue(content.Language, out var built)) _built[content.Language] = built = Build(content);
        _body.Content = built.Body;
    }

    private Button SwitchButton(ApplicationDisplayLanguage language)
    {
        var hebrew = language == ApplicationDisplayLanguage.Hebrew;
        var button = new Button
        {
            Content = hebrew ? FormulaGuide.Hebrew.SwitchHebrew : FormulaGuide.English.SwitchEnglish,
            Template = SwitchTemplate,
            Padding = new Thickness(8, 1, 8, 2),
            FontSize = 11.5,
            MinWidth = 44,
            Cursor = System.Windows.Input.Cursors.Hand,
            FlowDirection = hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        AutomationProperties.SetName(button, hebrew ? "Show the guide in Hebrew" : "Show the guide in English");
        button.Click += (_, _) => GuideLanguage = language;
        return button;
    }

    private static (FrameworkElement, List<(string, InlineFormulaElement)>) Build(FormulaGuideContent content)
    {
        var examples = new List<(string, InlineFormulaElement)>();
        var body = new StackPanel();
        body.Children.Add(Text(content.Intro, 12.5, FontWeights.Normal, muted: false, new Thickness(0, 0, 0, 2)));
        foreach (var section in content.Sections)
        {
            body.Children.Add(Heading(section.Title));
            foreach (var typed in section.Examples)
            {
                if (ShorthandMathInterpreter.Default.Interpret(typed) is not { } interpretation) continue;
                var formula = new InlineFormulaElement(interpretation.Latex, null, FormulaFontSize);
                examples.Add((typed, formula));
                body.Children.Add(Example(typed, formula));
            }
        }

        body.Children.Add(Heading(content.RulesTitle));
        foreach (var rule in content.Rules) body.Children.Add(Bullet(rule));
        body.Children.Add(Heading(content.UndoTitle));
        foreach (var rule in content.Undo) body.Children.Add(Bullet(rule));
        body.Children.Add(Heading(content.NothingTitle));
        body.Children.Add(Text(content.NothingIntro, 12.5, FontWeights.Normal, muted: false, new Thickness(0, 0, 0, 3)));
        body.Children.Add(Typed(string.Join("   ", content.LeftAlone), new Thickness(0, 0, 0, 4)));
        foreach (var rule in content.NothingRules) body.Children.Add(Bullet(rule));
        body.Children.Add(Heading(content.AliasesTitle));
        body.Children.Add(Text(content.Aliases, 12.5, FontWeights.Normal, muted: false, default));
        body.Children.Add(Heading(content.AiTitle));
        body.Children.Add(Text(content.Ai, 12.5, FontWeights.Normal, muted: false, default));
        return (body, examples);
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
