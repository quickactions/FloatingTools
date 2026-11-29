using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FloatingTools.App.Models;
using FloatingTools.App.Notes;

namespace FloatingTools.App.Converters;

/// <summary>
/// A note image's shown width (or, with the parameter "Height", its height) on the current page:
/// <see cref="NoteImageLayout"/> for the page's width — a chosen size relative to the page —
/// and, while a corner is dragged, the drag's preview width. Values: the image, then the page's
/// width; any further values are only there to make the binding re-evaluate (its width, its
/// relative size).
/// </summary>
public sealed class NoteImageDimensionConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Length < 2 || values[0] is not ImageNoteBlock image) return DependencyProperty.UnsetValue;
        var available = NoteImageLayout.AvailableWidth(values[1] is double page ? page : double.NaN);
        var width = image.PreviewWidth is { } preview && double.IsFinite(preview) && preview > 0
            ? double.IsFinite(available) ? Math.Min(preview, available) : preview
            : NoteImageLayout.Width(image, available);
        return string.Equals(parameter as string, "Height", StringComparison.OrdinalIgnoreCase) ? width / image.AspectRatio : width;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
