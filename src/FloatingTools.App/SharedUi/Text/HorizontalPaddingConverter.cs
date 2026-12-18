using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FloatingTools.App.SharedUi.Text;

/// <summary>
/// Keeps only the left and right of a <see cref="Thickness"/>. A TextBox already applies its own
/// Padding inside its text host, so the bordered template adds only the horizontal part again
/// (its established inset) and never the vertical part, which cut a single line short.
/// </summary>
public sealed class HorizontalPaddingConverter : IValueConverter
{
    public static HorizontalPaddingConverter Instance { get; } = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Thickness thickness ? new Thickness(thickness.Left, 0, thickness.Right, 0) : new Thickness();

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
