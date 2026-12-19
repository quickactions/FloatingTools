using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Shortcuts;

namespace FloatingTools.App.Controls;

/// <summary>
/// The keyboard shortcuts guide: every shortcut from the <see cref="ShortcutRegistry"/>, by
/// group, with where it works and the keys it has now (a changed shortcut shows its new keys).
/// Nothing is written here twice: the rows come from the registry. A Hebrew | English switch
/// shows the guide in either language without changing the app's; Hebrew reads right to left,
/// and keys always read left to right. A search box filters by name (in either language) or
/// by keys.
/// </summary>
public sealed class ShortcutGuidePanel : Border
{
    public static readonly DependencyProperty GuideLanguageProperty =
        DependencyProperty.Register(nameof(GuideLanguage), typeof(ApplicationDisplayLanguage), typeof(ShortcutGuidePanel),
            new PropertyMetadata(ApplicationDisplayLanguage.English, (panel, _) => ((ShortcutGuidePanel)panel).Rebuild()));

    private readonly ShortcutRegistry _registry;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _empty = new() { FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };

    public ShortcutGuidePanel(ShortcutRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        Padding = new Thickness(14, 10, 14, 12);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        SetResourceReference(BackgroundProperty, "FloatingToolsBrushSurfaceBase");
        SetResourceReference(BorderBrushProperty, "FloatingToolsBrushBorderDivider");
        AutomationProperties.SetName(this, "Keyboard shortcuts guide");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundPrimary");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundMuted");

        HebrewButton = SwitchButton(ApplicationDisplayLanguage.Hebrew, "עברית", "Show the guide in Hebrew");
        EnglishButton = SwitchButton(ApplicationDisplayLanguage.English, "English", "Show the guide in English");
        CloseButton = new Button
        {
            Content = new TextBlock { Text = "×", FontSize = 17, Margin = new Thickness(0, -2, 0, 0) },
            Width = 30,
            Height = 30,
            Margin = new Thickness(6, 0, 0, 0),
        };
        CloseButton.SetResourceReference(StyleProperty, "FloatingToolsSharedChromeButtonStyle");
        AutomationProperties.SetName(CloseButton, "Close the shortcuts guide");
        CloseButton.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);

        SearchBox = new TextBox { Margin = new Thickness(0, 8, 0, 4), MinHeight = 28, VerticalContentAlignment = VerticalAlignment.Center };
        SearchBox.SetResourceReference(StyleProperty, "FloatingToolsSharedBorderedTextBoxStyle");
        SearchBox.TextChanged += (_, _) => Rebuild();

        var switchPanel = new StackPanel { Orientation = Orientation.Horizontal, Children = { HebrewButton, EnglishButton }, VerticalAlignment = VerticalAlignment.Center };
        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(CloseButton, Dock.Right);
        DockPanel.SetDock(switchPanel, Dock.Right);
        header.Children.Add(CloseButton);
        header.Children.Add(switchPanel);
        header.Children.Add(_title);

        // The panel's own scrolling: the shared overlay scroll bar, content gutter and smooth
        // wheel, as in every tool list (never the default Windows scroll bar).
        var scroll = Scroll = new ScrollViewer
        {
            Content = new StackPanel { Children = { _rows, _empty } },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        scroll.SetResourceReference(StyleProperty, "FloatingToolsSharedScrollViewerStyle");
        scroll.SetResourceReference(Control.PaddingProperty, "FloatingToolsSpacingScrollContentGutter");
        SmoothWheelScrollBehavior.SetIsEnabled(scroll, true);
        var layout = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(SearchBox, Dock.Top);
        layout.Children.Add(header);
        layout.Children.Add(SearchBox);
        layout.Children.Add(scroll);
        Child = layout;
        _registry.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public event EventHandler? CloseRequested;

    public ApplicationDisplayLanguage GuideLanguage
    {
        get => (ApplicationDisplayLanguage)GetValue(GuideLanguageProperty);
        set => SetValue(GuideLanguageProperty, value);
    }

    internal Button HebrewButton { get; }

    internal Button EnglishButton { get; }

    internal Button CloseButton { get; }

    internal TextBox SearchBox { get; }

    internal ScrollViewer Scroll { get; }

    internal string TitleText => _title.Text;

    /// <summary>The rows shown now: (name, keys, scope).</summary>
    internal IReadOnlyList<(string Name, string Keys, string Scope)> VisibleRows =>
        _rows.Children.OfType<Grid>()
            .Select(row => (Text(row, 0), Text(row, 1), Text(row, 2)))
            .ToList();

    private static string Text(Grid row, int column) =>
        row.Children.OfType<FrameworkElement>().FirstOrDefault(child => Grid.GetColumn(child) == column) switch
        {
            TextBlock text => text.Text,
            Border { Child: TextBlock text } => text.Text,
            Border { Child: WrapPanel { Tag: string keys } } => keys,
            _ => string.Empty
        };

    private void Rebuild()
    {
        var hebrew = GuideLanguage == ApplicationDisplayLanguage.Hebrew;
        FlowDirection = hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _title.Text = hebrew ? "קיצורי מקלדת" : "Keyboard shortcuts";
        AutomationProperties.SetName(SearchBox, hebrew ? "חיפוש קיצור" : "Search shortcuts");
        SearchBox.ToolTip = hebrew ? "חיפוש לפי שם או מקשים" : "Search by name or keys";
        _empty.Text = hebrew ? "לא נמצא קיצור." : "No shortcut matches.";
        foreach (var (button, language) in new[] { (HebrewButton, ApplicationDisplayLanguage.Hebrew), (EnglishButton, ApplicationDisplayLanguage.English) })
        {
            var active = language == GuideLanguage;
            button.SetResourceReference(Control.BackgroundProperty, active ? "FloatingToolsBrushSurfaceSelected" : "FloatingToolsBrushSurfaceBase");
            button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, active ? "selected" : string.Empty);
        }

        var query = SearchBox.Text.Trim();
        _rows.Children.Clear();
        foreach (var group in _registry.Definitions.GroupBy(definition => definition.Group))
        {
            var rows = group
                .Select(definition => (Definition: definition, Keys: _registry.DisplayText(definition.Id)))
                .Where(row => query.Length == 0
                    || row.Definition.NameEn.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Definition.NameHe.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Keys.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (rows.Count == 0) continue;
            var heading = new TextBlock
            {
                Text = ShortcutCatalog.GroupName(group.Key, hebrew),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 3),
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundSecondary");
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            _rows.Children.Add(heading);
            foreach (var (definition, keys) in rows)
                _rows.Children.Add(Row(definition, keys, _registry.IsDisabled(definition.Id), hebrew));
        }

        _empty.Visibility = _rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Grid Row(ShortcutDefinition definition, string keys, bool turnedOff, bool hebrew)
    {
        var row = new ShortcutRow { Margin = new Thickness(0, 2, 0, 2) };
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock
        {
            Text = hebrew ? definition.NameHe : definition.NameEn,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundPrimary");
        var label = keys.Length > 0 ? keys
            : turnedOff ? (hebrew ? "כבוי" : "Off") : (hebrew ? "לא הוגדר" : "Not set");
        var keysText = KeysLabel(label, words: keys.Length == 0, hebrew);
        var chip = new Border
        {
            Child = keysText,
            Padding = new Thickness(6, 1, 6, 2),
            Margin = new Thickness(8, 0, 6, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        chip.SetResourceReference(BackgroundProperty, "FloatingToolsBrushSurfaceControl");
        chip.SetResourceReference(BorderBrushProperty, "FloatingToolsBrushBorderDivider");
        var scope = new TextBlock
        {
            Text = ShortcutCatalog.ScopeName(definition.Scope, hebrew),
            FontSize = 11,
            MinWidth = 46,
            VerticalAlignment = VerticalAlignment.Center,
        };
        scope.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundMuted");
        Grid.SetColumn(chip, 1);
        Grid.SetColumn(scope, 2);
        row.Children.Add(name);
        row.Children.Add(chip);
        row.Children.Add(scope);
        row.Parts = (name, chip, keysText, scope);
        AutomationProperties.SetName(row, $"{name.Text}: {label} ({scope.Text})");
        return row;
    }

    /// <summary>
    /// One unbroken piece of text per alternative shortcut, so a line breaks only between
    /// shortcuts and never inside one (before its "+").
    /// </summary>
    private static WrapPanel KeysLabel(string label, bool words, bool hebrew)
    {
        // Keys read left to right in both languages; words follow the guide's language.
        var panel = new WrapPanel
        {
            Tag = label,
            FlowDirection = words && hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        var chords = label.Split(" / ");
        for (var index = 0; index < chords.Length; index++)
        {
            var last = index == chords.Length - 1;
            var chord = new TextBlock
            {
                Text = last ? chords[index] : chords[index] + " /",
                FontSize = 12,
                FontFamily = new FontFamily("Segoe UI"),
                Margin = new Thickness(0, 0, last ? 0 : 3, 0),
            };
            chord.SetResourceReference(TextBlock.ForegroundProperty, "FloatingToolsBrushForegroundPrimary");
            panel.Children.Add(chord);
        }

        return panel;
    }

    /// <summary>
    /// Name, keys and scope on one line. When a long key list would squeeze the name, the name
    /// takes the whole first line and the keys move under it.
    /// </summary>
    private sealed class ShortcutRow : Grid
    {
        private const double ReadableNameWidth = 110;

        public (TextBlock Name, Border Chip, WrapPanel Keys, TextBlock Scope) Parts { get; set; }

        protected override Size MeasureOverride(Size constraint)
        {
            var (name, chip, keys, scope) = Parts;
            var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
            scope.Measure(unlimited);
            // A key list wider than the whole line wraps between its shortcuts.
            var room = chip.Margin.Left + chip.Margin.Right + chip.Padding.Left + chip.Padding.Right + 2;
            keys.MaxWidth = Math.Max(60, constraint.Width - scope.DesiredSize.Width - room);
            chip.Measure(unlimited);
            name.Measure(unlimited);
            var stacked = constraint.Width - chip.DesiredSize.Width - scope.DesiredSize.Width
                < Math.Min(name.DesiredSize.Width, ReadableNameWidth);
            SetColumnSpan(name, stacked ? 3 : 1);
            SetRow(chip, stacked ? 1 : 0);
            SetRow(scope, stacked ? 1 : 0);
            return base.MeasureOverride(constraint);
        }
    }

    private Button SwitchButton(ApplicationDisplayLanguage language, string label, string automationName)
    {
        var button = new Button
        {
            Content = label,
            Padding = new Thickness(8, 1, 8, 2),
            MinWidth = 50,
            MinHeight = 26,
            FontSize = 11.5,
            Margin = new Thickness(2, 0, 0, 0),
            FlowDirection = language == ApplicationDisplayLanguage.Hebrew ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Cursor = Cursors.Hand,
        };
        button.SetResourceReference(StyleProperty, "FloatingToolsSharedChromeButtonStyle");
        AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => GuideLanguage = language;
        return button;
    }
}
