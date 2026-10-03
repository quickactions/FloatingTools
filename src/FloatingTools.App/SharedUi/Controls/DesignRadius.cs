using System.Windows;

namespace FloatingTools.App.SharedUi.Controls;

/// <summary>Reads radii from the design system so code never repeats the XAML values.</summary>
internal static class DesignRadius
{
    internal const string OuterKey = "FloatingToolsRadiusOuter";

    internal static double Outer(FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return ((CornerRadius)owner.FindResource(OuterKey)).TopLeft;
    }
}
