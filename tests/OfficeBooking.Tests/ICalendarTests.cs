using System.Text;
using OfficeBooking.Calendar;

namespace OfficeBooking.Tests;

public sealed class ICalendarTests
{
    private static readonly DateTime Start = new(2027, 3, 23, 7, 0, 0, DateTimeKind.Utc);

    private static IcsEvent Event(string summary, string? description = null, bool cancelled = false) =>
        new(Guid.Parse("8b0d1c38-6f6e-4c64-9a53-0c7d1a7d2f10"), 2, Start, Start.AddHours(1), summary, "Spruce, 2nd floor", description, cancelled, Start);

    [Fact]
    public void Writes_a_valid_calendar_with_crlf_line_endings()
    {
        var ics = ICalendar.Write([Event("Team meeting")], "My bookings");

        Assert.StartsWith("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n", ics, StringComparison.Ordinal);
        Assert.EndsWith("END:VCALENDAR\r\n", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", ics.Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("UID:8b0d1c386f6e4c649a530c7d1a7d2f10@office-booking\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("DTSTART:20270323T070000Z\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("DTEND:20270323T080000Z\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("SEQUENCE:2\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Team meeting\r\n", ics, StringComparison.Ordinal);
        Assert.Contains(@"LOCATION:Spruce\, 2nd floor" + "\r\n", ics, StringComparison.Ordinal);
    }

    [Fact]
    public void Escapes_special_characters()
    {
        Assert.Equal(@"a\\b\;c\,d\ne\nf", ICalendar.Escape(@"a\b;c,d" + "\r\ne\nf"));
    }

    [Fact]
    public void Cancelled_events_are_marked_cancelled()
    {
        var ics = ICalendar.Write([Event("Team meeting", cancelled: true)], "My bookings", "CANCEL");

        Assert.Contains("METHOD:CANCEL\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("STATUS:CANCELLED\r\n", ics, StringComparison.Ordinal);
    }

    [Fact]
    public void Folds_long_lines_at_75_octets_without_splitting_characters()
    {
        var summary = string.Concat(Enumerable.Repeat("Äänekoski ", 20));

        var ics = ICalendar.Write([Event(summary, description: new string('x', 300))], "Varaukset");

        var lines = ics.Split("\r\n");
        Assert.All(lines, line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        var unfolded = ics.Replace("\r\n ", "", StringComparison.Ordinal);
        Assert.Contains($"SUMMARY:{summary.TrimEnd()}", unfolded, StringComparison.Ordinal);
        Assert.DoesNotContain("�", Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(ics)), StringComparison.Ordinal);
    }
}
