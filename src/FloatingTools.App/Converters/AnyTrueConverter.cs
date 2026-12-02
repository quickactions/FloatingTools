using System.Globalization;
using System.Windows.Data;

namespace FloatingTools.App.Converters;

/// <summary>
/// True when any bound value is <c>true</c>. Lets one trigger read "hovered, or its menu is
/// open" as a single condition, so its enter and exit animations run once for the combined state.
/// </summary>
public sealed class AnyTrueConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Any(value => value is true);

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
