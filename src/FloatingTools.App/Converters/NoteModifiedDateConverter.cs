using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace FloatingTools.App.Converters;

/// <summary>
/// N7: the compact "modified" value beside a note's title in the Notes list, so notes with the
/// same title can be told apart: the time for today, month and day this year, month, day and
/// year before that.
///
/// N7C: words and order follow the Notes interface language (values: the date, then that
/// language's culture), never the Windows regional language, so an English interface never
/// shows a Hebrew month name. Only the 12/24-hour choice comes from the regional settings.
/// Month names are abbreviated and no date is all digits (day/month order differs by region).
/// </summary>
public sealed partial class NoteModifiedDateConverter : IMultiValueConverter
{
    /// <summary>The current time (tests pin it).</summary>
    internal static Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length > 0 && values[0] is DateTimeOffset modified
            ? Format(modified, Now(), values.Length > 1 && values[1] is CultureInfo ui ? ui : CultureInfo.GetCultureInfo("en-US"), CultureInfo.CurrentCulture)
            : string.Empty;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <param name="ui">The interface language: month names, word order, AM/PM.</param>
    /// <param name="regional">The user's regional settings: only whether time is 12- or 24-hour.</param>
    public static string Format(DateTimeOffset modified, DateTimeOffset now, CultureInfo ui, CultureInfo regional)
    {
        var local = modified.ToLocalTime();
        var today = now.ToLocalTime();
        if (local.Date == today.Date) return local.ToString(regional.DateTimeFormat.ShortTimePattern, ui);
        return local.Year == today.Year
            ? local.ToString(Abbreviated(ui.DateTimeFormat.MonthDayPattern), ui)
            : local.ToString(Abbreviated(WithoutWeekday().Replace(ui.DateTimeFormat.LongDatePattern, string.Empty).Trim()), ui);
    }

    private static string Abbreviated(string pattern) => pattern.Replace("MMMM", "MMM", StringComparison.Ordinal);

    // "dddd, MMMM d, yyyy" -> "MMMM d, yyyy"; "dddd dd MMMM yyyy" -> "dd MMMM yyyy".
    [GeneratedRegex(@"d{4}[,\s]*|[,\s]*d{4}")]
    private static partial Regex WithoutWeekday();
}
