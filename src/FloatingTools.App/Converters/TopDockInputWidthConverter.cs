using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FloatingTools.App.Converters;

public sealed class TopDockInputWidthConverter : IValueConverter
{
    // Shared Top Dock content widths as a fraction of the tool width; one 0.05 step
    // narrower than the previous 0.525 / 0.85.
    public const double WidthRatio = 0.475;
    public const double ComposerWidthRatio = 0.80;
    public double Ratio { get; set; } = WidthRatio;

    public object Convert(object value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double width && double.IsFinite(width) && width > 0
            ? width * Ratio
            : DependencyProperty.UnsetValue;

    public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
