using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FloatingTools.App.Converters;

public sealed class TopDockInputWidthConverter : IValueConverter
{
    public const double WidthRatio = 0.525;
    public const double ComposerWidthRatio = 0.85;
    public double Ratio { get; set; } = WidthRatio;

    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double width && double.IsFinite(width) && width > 0
            ? width * Ratio
            : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
