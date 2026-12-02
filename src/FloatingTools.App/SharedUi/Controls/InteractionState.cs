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
}
