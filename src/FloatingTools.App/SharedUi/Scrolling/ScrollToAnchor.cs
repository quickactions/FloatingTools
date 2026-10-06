using System.Windows;

namespace FloatingTools.App.SharedUi.Scrolling;

public static class ScrollToAnchor
{
    public static readonly DependencyProperty HasUnseenContentProperty =
        DependencyProperty.RegisterAttached(
            "HasUnseenContent", typeof(bool), typeof(ScrollToAnchor),
            new PropertyMetadata(false));

    public static bool GetHasUnseenContent(DependencyObject element) =>
        (bool)element.GetValue(HasUnseenContentProperty);

    public static void SetHasUnseenContent(DependencyObject element, bool value) =>
        element.SetValue(HasUnseenContentProperty, value);
}
