using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using FloatingTools.App.SharedUi.Controls;

namespace FloatingTools.App.Controls;

/// <summary>
/// N7D: keeps a settings dropdown's open list inside the page that shows it. A WPF ComboBox
/// list is a Popup (its own window), free to hang past the FloatingTools panel's edge into the
/// desktop. On opening, this decides where the list goes, measured against the settings page
/// (the nearest <see cref="SettingsPageShell"/>, else the window's content):
///
/// - below the box when the whole list fits there (as before);
/// - else above it, when it fits there;
/// - else on the roomier side, showing fewer rows (whole rows, at least two) and scrolling.
///
/// It is still the native ComboBox list, so the keyboard, the screen reader and the rest are
/// unchanged; only its placement, height and width are bounded.
/// </summary>
public static class ComboBoxContainmentBehavior
{
    /// <summary>Space kept between the list and the page's edge.</summary>
    public const double EdgeMargin = 4;

    /// <summary>The fewest rows a list is ever cut down to.</summary>
    public const int MinimumRows = 2;

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(ComboBoxContainmentBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) =>
        element.SetValue(IsEnabledProperty, value);

    public static bool GetIsEnabled(DependencyObject element) =>
        (bool)element.GetValue(IsEnabledProperty);

    private static void OnIsEnabledChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        if (dependencyObject is not ComboBox comboBox) return;
        comboBox.DropDownOpened -= OnDropDownOpened;
        if (e.NewValue is true) comboBox.DropDownOpened += OnDropDownOpened;
    }

    private static void OnDropDownOpened(object? sender, EventArgs e)
    {
        if (sender is ComboBox comboBox) Place(comboBox);
    }

    /// <summary>Where the list opens, how tall it may be, how wide.</summary>
    public readonly record struct Placement(PlacementMode Mode, double MaxHeight, double MaxWidth);

    /// <summary>
    /// The list's placement for a box at <paramref name="box"/> on a page of
    /// <paramref name="page"/> size: <paramref name="wanted"/> is the list's full height (its
    /// rows and chrome, at most the configured cap), <paramref name="row"/> one row's height,
    /// <paramref name="chrome"/> the list's padding and border, <paramref name="gap"/> the
    /// space between box and list.
    /// </summary>
    public static Placement Decide(Rect box, Size page, double wanted, double row, double chrome, double gap, double cap)
    {
        var below = page.Height - box.Bottom - gap - EdgeMargin;
        var above = box.Top - gap - EdgeMargin;
        var width = Math.Max(box.Width, page.Width - box.Left - EdgeMargin);
        if (below >= wanted) return new(PlacementMode.Bottom, cap, width);
        if (above >= wanted) return new(PlacementMode.Top, cap, width);

        var (mode, room) = below >= above ? (PlacementMode.Bottom, below) : (PlacementMode.Top, above);
        var rows = Math.Max(MinimumRows, (int)Math.Floor((room - chrome) / row));
        return new(mode, Math.Min(cap, (rows * row) + chrome), width);
    }

    private static void Place(ComboBox comboBox)
    {
        if (comboBox.Template?.FindName("PART_Popup", comboBox) is not Popup { Child: FrameworkElement list } popup) return;
        var page = Page(comboBox);
        if (page is null || page.ActualHeight <= 0 || !page.IsAncestorOf(comboBox)) return;

        var box = comboBox.TransformToAncestor(page).TransformBounds(new Rect(comboBox.RenderSize));
        var row = comboBox.TryFindResource("FloatingToolsSizeDropDownItemHeight") is double height ? height : 28;
        var (chrome, gap) = list is Border border
            ? (border.Padding.Top + border.Padding.Bottom + border.BorderThickness.Top + border.BorderThickness.Bottom, Math.Max(border.Margin.Top, border.Margin.Bottom))
            : (0d, 0d);
        var cap = comboBox.MaxDropDownHeight;
        var wanted = Math.Min(cap, (comboBox.Items.Count * row) + chrome);
        var placement = Decide(box, new Size(page.ActualWidth, page.ActualHeight), wanted, row, chrome, gap, cap);

        popup.SetCurrentValue(Popup.PlacementProperty, placement.Mode);
        list.SetCurrentValue(FrameworkElement.MarginProperty,
            placement.Mode == PlacementMode.Top ? new Thickness(0, 0, 0, gap) : new Thickness(0, gap, 0, 0));
        list.SetCurrentValue(FrameworkElement.MaxHeightProperty, placement.MaxHeight);
        list.SetCurrentValue(FrameworkElement.MaxWidthProperty, placement.MaxWidth);
    }

    // The settings page that shows the box; outside one, the window's content.
    private static FrameworkElement? Page(DependencyObject element)
    {
        for (var current = element; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is SettingsPageShell shell) return shell;
        }

        return Window.GetWindow(element)?.Content as FrameworkElement;
    }
}
