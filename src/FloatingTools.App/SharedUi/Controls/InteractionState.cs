using System.Windows;

namespace FloatingTools.App.SharedUi.Controls;

public static class InteractionState
{
    public static readonly DependencyProperty IsNavigationActiveProperty =
        DependencyProperty.RegisterAttached("IsNavigationActive", typeof(bool),
            typeof(InteractionState), new FrameworkPropertyMetadata(false));

    public static bool GetIsNavigationActive(DependencyObject element) =>
        (bool)element.GetValue(IsNavigationActiveProperty);

    public static void SetIsNavigationActive(DependencyObject element, bool value) =>
        element.SetValue(IsNavigationActiveProperty, value);

    /// <summary>A connector that is visually present, so neighbours square against it.</summary>
    public static readonly DependencyProperty IsPresentProperty =
        DependencyProperty.RegisterAttached("IsPresent", typeof(bool),
            typeof(InteractionState), new FrameworkPropertyMetadata(false));

    public static bool GetIsPresent(DependencyObject element) =>
        (bool)element.GetValue(IsPresentProperty);

    public static void SetIsPresent(DependencyObject element, bool value) =>
        element.SetValue(IsPresentProperty, value);

    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.RegisterAttached("IsSelected", typeof(bool),
            typeof(InteractionState), new FrameworkPropertyMetadata(false));

    public static bool GetIsSelected(DependencyObject element) =>
        (bool)element.GetValue(IsSelectedProperty);

    public static void SetIsSelected(DependencyObject element, bool value) =>
        element.SetValue(IsSelectedProperty, value);

    /// <summary>
    /// The control's menu is open (set by <see cref="AnchoredMenu"/>): the control shows an open
    /// state, and a hover-revealed row it belongs to stays shown until the menu closes.
    /// </summary>
    public static readonly DependencyProperty IsMenuOpenProperty =
        DependencyProperty.RegisterAttached("IsMenuOpen", typeof(bool),
            typeof(InteractionState), new FrameworkPropertyMetadata(false));

    public static bool GetIsMenuOpen(DependencyObject element) =>
        (bool)element.GetValue(IsMenuOpenProperty);

    public static void SetIsMenuOpen(DependencyObject element, bool value) =>
        element.SetValue(IsMenuOpenProperty, value);

    /// <summary>The control's own hue (a toolbar tile's tool colour): its selected edge.</summary>
    public static readonly DependencyProperty AccentBrushProperty =
        DependencyProperty.RegisterAttached("AccentBrush", typeof(System.Windows.Media.Brush),
            typeof(InteractionState), new FrameworkPropertyMetadata(null));

    public static System.Windows.Media.Brush? GetAccentBrush(DependencyObject element) =>
        (System.Windows.Media.Brush?)element.GetValue(AccentBrushProperty);

    public static void SetAccentBrush(DependencyObject element, System.Windows.Media.Brush? value) =>
        element.SetValue(AccentBrushProperty, value);

    /// <summary>A restrained tint of <see cref="AccentBrushProperty"/>: the selected background.</summary>
    public static readonly DependencyProperty AccentTintBrushProperty =
        DependencyProperty.RegisterAttached("AccentTintBrush", typeof(System.Windows.Media.Brush),
            typeof(InteractionState), new FrameworkPropertyMetadata(null));

    public static System.Windows.Media.Brush? GetAccentTintBrush(DependencyObject element) =>
        (System.Windows.Media.Brush?)element.GetValue(AccentTintBrushProperty);

    public static void SetAccentTintBrush(DependencyObject element, System.Windows.Media.Brush? value) =>
        element.SetValue(AccentTintBrushProperty, value);

    /// <summary>The side of a selected tile that carries the accent edge (away from the panel).</summary>
    public static readonly DependencyProperty AccentEdgeProperty =
        DependencyProperty.RegisterAttached("AccentEdge", typeof(System.Windows.Controls.Dock),
            typeof(InteractionState), new FrameworkPropertyMetadata(System.Windows.Controls.Dock.Left));

    public static System.Windows.Controls.Dock GetAccentEdge(DependencyObject element) =>
        (System.Windows.Controls.Dock)element.GetValue(AccentEdgeProperty);

    public static void SetAccentEdge(DependencyObject element, System.Windows.Controls.Dock value) =>
        element.SetValue(AccentEdgeProperty, value);
}
