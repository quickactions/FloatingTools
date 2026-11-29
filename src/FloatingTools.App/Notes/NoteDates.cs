using System.Globalization;
using System.Text.RegularExpressions;
using FloatingTools.App.Models;

namespace FloatingTools.App.Notes;

/// <summary>
/// A note's dates as the note page shows them: a compact line with the creation date
/// ("Created Nov 16, 2026"), and the details (creation and last modification, with times) for
/// its tooltip. Words, month names and order follow the Notes interface language; only the
/// 12/24-hour choice comes from the regional settings (as in the notes list). A note whose
/// creation was never recorded (an older format) says so: no date is ever made up for it.
/// </summary>
public static partial class NoteDates
{
    /// <summary>Whether a stored date is a real one (older formats leave it unset).</summary>
    public static bool IsRecorded(DateTimeOffset value) => value.UtcDateTime.Year > 1;

    public static string Line(NoteDocument note, CultureInfo ui)
    {
        var words = Words.For(ui);
        return IsRecorded(note.CreatedAt) ? words.Created + " " + Date(note.CreatedAt, ui)
            : IsRecorded(note.UpdatedAt) ? words.Modified + " " + Date(note.UpdatedAt, ui)
            : string.Empty;
    }

    public static string Details(NoteDocument note, CultureInfo ui, CultureInfo regional)
    {
        var words = Words.For(ui);
        var created = IsRecorded(note.CreatedAt) ? words.CreatedDetail + ": " + DateAndTime(note.CreatedAt, ui, regional) : words.NotRecorded;
        return IsRecorded(note.UpdatedAt) ? created + "\n" + words.ModifiedDetail + ": " + DateAndTime(note.UpdatedAt, ui, regional) : created;
    }

    // "MMMM d, yyyy" without the weekday, month abbreviated: never all digits (day/month order differs by region).
    private static string Date(DateTimeOffset value, CultureInfo ui) =>
        value.ToLocalTime().ToString(
            WithoutWeekday().Replace(ui.DateTimeFormat.LongDatePattern, string.Empty).Trim().Replace("MMMM", "MMM", StringComparison.Ordinal), ui);

    private static string DateAndTime(DateTimeOffset value, CultureInfo ui, CultureInfo regional) =>
        value.ToLocalTime().ToString(ui.DateTimeFormat.LongDatePattern, ui) + ", " + value.ToLocalTime().ToString(regional.DateTimeFormat.ShortTimePattern, ui);

    [GeneratedRegex(@"d{4}[,\s]*|[,\s]*d{4}")]
    private static partial Regex WithoutWeekday();

    private sealed record Words(string Created, string Modified, string CreatedDetail, string ModifiedDetail, string NotRecorded)
    {
        private static readonly Words English = new("Created", "Modified", "Created", "Last modified", "Creation date not recorded");
        private static readonly Words Hebrew = new("נוצר", "עודכן", "תאריך יצירה", "עדכון אחרון", "תאריך היצירה לא נשמר");

        public static Words For(CultureInfo ui) => ui.TwoLetterISOLanguageName == "he" ? Hebrew : English;
    }
}
