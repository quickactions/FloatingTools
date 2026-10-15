using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FloatingTools.App.SharedUi.Direction;

namespace FloatingTools.App.Converters;

/// <summary>
/// N7C: a note title keeps its own reading direction but always starts at the interface's
/// start edge, so every title in the Notes list (and the header) begins at the same place
/// whatever its language. Values: the title, then the Notes UI flow direction.
///
/// Bound to FlowDirection it gives the title's reading direction (its first strong letter; a
/// title without one follows the interface). Bound to TextAlignment it gives the alignment,
/// relative to that direction, that puts the title at the interface's start edge: Left where
/// the two directions agree, else Right.
/// </summary>
public sealed class NoteTitleStartAlignmentConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var ui = values.Length > 1 && values[1] is FlowDirection direction ? direction : FlowDirection.LeftToRight;
        var content = ContentDirection(values.Length > 0 ? values[0] as string : null, ui);
        return targetType == typeof(FlowDirection) ? content : For(content, ui);
    }

    public static FlowDirection ContentDirection(string? title, FlowDirection ui) =>
        TextDirectionResolver.Resolve(title).Direction switch
        {
            TextDirection.RightToLeft => FlowDirection.RightToLeft,
            TextDirection.LeftToRight => FlowDirection.LeftToRight,
            _ => ui
        };

    public static TextAlignment For(FlowDirection content, FlowDirection ui) =>
        content == ui ? TextAlignment.Left : TextAlignment.Right;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
