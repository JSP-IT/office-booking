using System.Globalization;

namespace OfficeBooking.Localization;

/// <summary>Date and time formats for the current language.</summary>
public static class Formats
{
    private static CultureInfo Culture => Text.Culture(Text.CurrentLanguage);

    private static bool Finnish => Text.CurrentLanguage == "fi";

    /// <summary>"7.12.2026" or "7 Dec 2026".</summary>
    public static string Date(DateOnly date) => date.ToString(Finnish ? "d.M.yyyy" : "d MMM yyyy", Culture);

    /// <summary>"ma 7.12." or "Mon 7 Dec".</summary>
    public static string ShortDay(DateOnly date) => date.ToString(Finnish ? "ddd d.M." : "ddd d MMM", Culture);

    /// <summary>"maanantai 7.12.2026" or "Monday 7 December 2026".</summary>
    public static string LongDate(DateOnly date) => date.ToString(Finnish ? "dddd d.M.yyyy" : "dddd d MMMM yyyy", Culture);

    /// <summary>"joulukuu 2026" or "December 2026".</summary>
    public static string Month(DateOnly date)
    {
        var text = date.ToString("MMMM yyyy", Culture);
        return char.ToUpper(text[0], Culture) + text[1..];
    }

    public static string WeekdayShort(DayOfWeek day) => Culture.DateTimeFormat.GetAbbreviatedDayName(day);

    public static string Weekday(DayOfWeek day)
    {
        var name = Culture.DateTimeFormat.GetDayName(day);
        return char.ToUpper(name[0], Culture) + name[1..];
    }

    /// <summary>"09:30" (24-hour clock in both languages); 1440 is shown as 24:00.</summary>
    public static string Time(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    public static string Time(DateTime local) => local.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static int IsoWeek(DateOnly date) => ISOWeek.GetWeekOfYear(date.ToDateTime(TimeOnly.MinValue));

    public static string Duration(int minutes)
    {
        var hours = minutes / 60;
        var rest = minutes % 60;
        return (hours, rest) switch
        {
            (0, _) => $"{rest} min",
            (_, 0) => $"{hours} h",
            _ => $"{hours} h {rest} min",
        };
    }
}
