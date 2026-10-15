using System.Globalization;
using FloatingTools.App.Converters;

namespace FloatingTools.Tests.Converters;

/// <summary>
/// The compact modified date beside each title in the Notes list (N7), in the language of
/// the Notes interface, never the Windows regional language (N7C).
/// </summary>
[Collection(WpfResourceCollection.Name)] // pins the shared clock: never beside a list being drawn
public sealed class NoteModifiedDateConverterTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 10, 15, 16, 30, 0, TimeSpan.Zero).ToLocalTime();
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private static DateTimeOffset At(int year, int month, int day, int hour = 12, int minute = 0) =>
        new(new DateTime(year, month, day, hour, minute, 0), Now.Offset);

    [Fact]
    public void AnEnglishInterface_ShowsEnglishMonths_EvenWithHebrewRegionalSettings()
    {
        Assert.Equal("Oct 14", NoteModifiedDateConverter.Format(At(2026, 10, 14), Now, English, Hebrew));
        Assert.Equal("Mar 3", NoteModifiedDateConverter.Format(At(2026, 3, 3), Now, English, Hebrew));
        Assert.Equal("Oct 14, 2025", NoteModifiedDateConverter.Format(At(2025, 10, 14), Now, English, Hebrew));
        Assert.DoesNotContain("אוק", NoteModifiedDateConverter.Format(At(2026, 10, 14), Now, English, Hebrew));
    }

    [Fact]
    public void Today_ShowsTheTime_InTheRegional12Or24HourStyle()
    {
        var afternoon = new DateTimeOffset(new DateTime(Now.Year, Now.Month, Now.Day, 13, 5, 0), Now.Offset);
        Assert.Equal("13:05", NoteModifiedDateConverter.Format(afternoon, Now, English, Hebrew));     // 24-hour region
        var twelveHour = NoteModifiedDateConverter.Format(afternoon, Now, English, English);           // 12-hour region, English words
        Assert.StartsWith("1:05", twelveHour);
        Assert.EndsWith("PM", twelveHour);
    }

    [Fact]
    public void AHebrewInterface_WouldUseHebrewOrder_AndNeverDigitsOnly()
    {
        // The day before the month, as Hebrew writes it (for when Notes is localized).
        var thisYear = NoteModifiedDateConverter.Format(At(2026, 10, 14), Now, Hebrew, Hebrew);
        Assert.StartsWith("14 ", thisYear);
        Assert.Contains(Hebrew.DateTimeFormat.AbbreviatedMonthNames[9].TrimEnd('׳', '\''), thisYear);
        var older = NoteModifiedDateConverter.Format(At(2025, 10, 14), Now, Hebrew, Hebrew);
        Assert.Contains("2025", older);
        Assert.DoesNotContain("/", older);
        Assert.DoesNotContain("/", NoteModifiedDateConverter.Format(At(2025, 10, 14), Now, English, English));
    }

    [Fact]
    public void TheConverter_UsesTheClockAndTheInterfaceCulture_AndShowsNothingForAnythingElse()
    {
        var previous = NoteModifiedDateConverter.Now;
        try
        {
            NoteModifiedDateConverter.Now = () => Now;
            var converter = new NoteModifiedDateConverter();
            Assert.Equal("Oct 14, 2025", converter.Convert([At(2025, 10, 14), English], typeof(string), null!, Hebrew));
            Assert.Equal("Oct 14, 2025", converter.Convert([At(2025, 10, 14)], typeof(string), null!, Hebrew)); // English by default
            Assert.Equal(string.Empty, converter.Convert([null!, English], typeof(string), null!, English));
        }
        finally
        {
            NoteModifiedDateConverter.Now = previous;
        }
    }
}
