using OfficeBooking.Domain;

namespace OfficeBooking.Scheduling;

public sealed record RecurrenceRequest(RecurrenceFrequency Frequency, int Interval, WeekdaySet Weekdays, DateOnly UntilDate);

/// <summary>Expands a recurrence rule into local dates. Times are applied separately, per date, in local time.</summary>
public static class Recurrence
{
    public const int MaxOccurrences = 100;

    /// <summary>
    /// The dates of the series starting on <paramref name="first"/> (always included) up to the until date.
    /// Daily series skip days when the office is closed. Returns null when the series would have more than
    /// <see cref="MaxOccurrences"/> dates.
    /// </summary>
    public static IReadOnlyList<DateOnly>? Dates(DateOnly first, RecurrenceRequest rule, Func<DayOfWeek, bool> isOpenDay)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rule.Interval, 1);
        var dates = new List<DateOnly> { first };
        var firstWeek = StartOfWeek(first);

        for (var date = first.AddDays(1); date <= rule.UntilDate; date = date.AddDays(1))
        {
            var include = rule.Frequency switch
            {
                RecurrenceFrequency.Daily => isOpenDay(date.DayOfWeek) && (date.DayNumber - first.DayNumber) % rule.Interval == 0,
                _ => rule.Weekdays.Contains(date.DayOfWeek)
                    && (StartOfWeek(date).DayNumber - firstWeek.DayNumber) / 7 % rule.Interval == 0,
            };
            if (include)
            {
                if (dates.Count == MaxOccurrences)
                {
                    return null;
                }
                dates.Add(date);
            }
        }
        return dates;
    }

    public static DateOnly StartOfWeek(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
