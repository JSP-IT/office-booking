using System.Globalization;
using System.Text;

namespace OfficeBooking.Calendar;

public sealed record IcsEvent(
    Guid Uid,
    int Sequence,
    DateTime StartUtc,
    DateTime EndUtc,
    string Summary,
    string? Location,
    string? Description,
    bool Cancelled,
    DateTime StampUtc);

/// <summary>Writes iCalendar (RFC 5545) files that calendar programs such as Outlook and Google Calendar import.</summary>
public static class ICalendar
{
    public const string ContentType = "text/calendar; charset=utf-8";

    public static string Write(IEnumerable<IcsEvent> events, string calendarName, string method = "PUBLISH")
    {
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR",
            "VERSION:2.0",
            $"PRODID:-//JSP-IT//Office Booking {typeof(ICalendar).Assembly.GetName().Version?.ToString(3)}//EN",
            "CALSCALE:GREGORIAN",
            $"METHOD:{method}",
            $"X-WR-CALNAME:{Escape(calendarName)}",
        };
        foreach (var e in events)
        {
            lines.Add("BEGIN:VEVENT");
            lines.Add($"UID:{e.Uid:N}@office-booking");
            lines.Add($"DTSTAMP:{Utc(e.StampUtc)}");
            lines.Add($"DTSTART:{Utc(e.StartUtc)}");
            lines.Add($"DTEND:{Utc(e.EndUtc)}");
            lines.Add($"SEQUENCE:{e.Sequence.ToString(CultureInfo.InvariantCulture)}");
            lines.Add($"SUMMARY:{Escape(e.Summary)}");
            if (!string.IsNullOrWhiteSpace(e.Location))
            {
                lines.Add($"LOCATION:{Escape(e.Location)}");
            }
            if (!string.IsNullOrWhiteSpace(e.Description))
            {
                lines.Add($"DESCRIPTION:{Escape(e.Description)}");
            }
            lines.Add($"STATUS:{(e.Cancelled ? "CANCELLED" : "CONFIRMED")}");
            lines.Add("TRANSP:OPAQUE");
            lines.Add("END:VEVENT");
        }
        lines.Add("END:VCALENDAR");

        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            Fold(builder, line);
        }
        return builder.ToString();
    }

    public static string Utc(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Escapes text values: backslash, semicolon, comma and line breaks (RFC 5545, 3.3.11).</summary>
    public static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\n", StringComparison.Ordinal);

    /// <summary>Folds a content line into lines of at most 75 octets (UTF-8), never splitting a character.</summary>
    private static void Fold(StringBuilder builder, string line)
    {
        var limit = 75;
        var octets = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(line);
        while (enumerator.MoveNext())
        {
            var element = (string)enumerator.Current;
            var size = Encoding.UTF8.GetByteCount(element);
            if (octets + size > limit)
            {
                builder.Append("\r\n ");
                octets = 1;
                limit = 75;
            }
            builder.Append(element);
            octets += size;
        }
        builder.Append("\r\n");
    }
}
