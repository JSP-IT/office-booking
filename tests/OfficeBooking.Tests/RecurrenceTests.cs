using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

public sealed class RecurrenceTests : IAsyncLifetime
{
    private TestApp app = null!;
    private User emma = null!;
    private Resource room = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        emma = await app.UserAsync("Emma");
        room = await app.ResourceAsync("Spruce");
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task A_weekly_series_keeps_its_local_time_across_the_daylight_saving_change()
    {
        var rule = new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekdaySet.Monday, Monday.AddDays(14));

        var created = await app.Bookings.CreateSeriesAsync(As(emma), Request(room, Monday, "09:00", "10:00"), rule, skipUnavailable: false);

        Assert.Equal(3, created.Count);
        // 09:00 in Helsinki is 07:00 UTC in winter time (UTC+2) and 06:00 UTC in summer time (UTC+3).
        Assert.Equal(new DateTime(2027, 3, 22, 7, 0, 0, DateTimeKind.Utc), created[0].StartUtc);
        Assert.Equal(new DateTime(2027, 3, 29, 6, 0, 0, DateTimeKind.Utc), created[1].StartUtc);
        Assert.Equal(new DateTime(2027, 4, 5, 6, 0, 0, DateTimeKind.Utc), created[2].StartUtc);
        Assert.All(created, b => Assert.Equal(9 * 60, app.Settings.Clock.LocalMinute(b.StartUtc)));
        Assert.All(created, b => Assert.Equal(created[0].SeriesId, b.SeriesId));
    }

    [Fact]
    public async Task A_daily_series_skips_days_when_the_office_is_closed()
    {
        var rule = new RecurrenceRequest(RecurrenceFrequency.Daily, 1, WeekdaySet.None, Monday.AddDays(13));

        var created = await app.Bookings.CreateSeriesAsync(As(emma), Request(room, Monday, "13:00", "14:00"), rule, skipUnavailable: false);

        Assert.Equal(10, created.Count);
        Assert.DoesNotContain(created, b => app.Settings.Clock.ToLocal(b.StartUtc).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
    }

    [Fact]
    public async Task A_series_with_a_conflict_is_rejected_or_skips_the_conflicting_date()
    {
        var oliver = await app.UserAsync("Oliver");
        await app.Bookings.CreateAsync(As(oliver), Request(room, Monday.AddDays(7), "09:30", "10:30"));
        var rule = new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekdaySet.Monday, Monday.AddDays(21));
        var request = Request(room, Monday, "09:00", "10:00");

        var preview = await app.Bookings.PreviewSeriesAsync(As(emma), request, rule);
        Assert.Equal([true, false, true, true], preview.Select(p => p.IsBookable));
        Assert.Equal(BookingProblem.Overlap, preview[1].Problem);

        var ex = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.CreateSeriesAsync(As(emma), request, rule, skipUnavailable: false));
        Assert.Equal(BookingProblem.Overlap, ex.Problem);
        Assert.Empty(await app.Calendar.MyBookingsAsync(As(emma), upcoming: true));

        var created = await app.Bookings.CreateSeriesAsync(As(emma), request, rule, skipUnavailable: true);
        Assert.Equal(3, created.Count);
    }

    [Fact]
    public async Task Too_long_series_are_rejected()
    {
        var rule = new RecurrenceRequest(RecurrenceFrequency.Daily, 1, WeekdaySet.None, Monday.AddDays(170));

        var ex = await Assert.ThrowsAsync<BookingException>(
            () => app.Bookings.CreateSeriesAsync(As(emma), Request(room, Monday, "13:00", "14:00"), rule, skipUnavailable: true));

        Assert.Equal(BookingProblem.SeriesTooLong, ex.Problem);
    }

    [Fact]
    public void Every_second_week_on_two_weekdays()
    {
        var rule = new RecurrenceRequest(RecurrenceFrequency.Weekly, 2, WeekdaySet.Tuesday | WeekdaySet.Thursday, Monday.AddDays(30));

        var dates = Recurrence.Dates(Monday.AddDays(1), rule, _ => true)!;

        Assert.Equal(
            [Monday.AddDays(1), Monday.AddDays(3), Monday.AddDays(15), Monday.AddDays(17), Monday.AddDays(29)],
            dates);
    }

    [Fact]
    public void The_daylight_saving_gap_is_rejected_for_single_bookings_and_shifted_for_series()
    {
        var clock = new OfficeClock(OfficeClock.FindZone("Europe/Helsinki"), new ManualTime(StartTime));
        var sunday = new DateOnly(2027, 3, 28);

        Assert.Null(clock.ToUtc(sunday, Minute("03:30")));
        Assert.Equal(new DateTime(2027, 3, 28, 1, 30, 0, DateTimeKind.Utc), clock.ToUtc(sunday, Minute("03:30"), GapHandling.ShiftForward));
    }

    [Fact]
    public void A_repeated_hour_means_its_first_occurrence()
    {
        var clock = new OfficeClock(OfficeClock.FindZone("Europe/Helsinki"), new ManualTime(StartTime));

        // On 31 October 2027 the clocks go back from 04:00 to 03:00; 03:30 happens twice.
        Assert.Equal(new DateTime(2027, 10, 31, 0, 30, 0, DateTimeKind.Utc), clock.ToUtc(new DateOnly(2027, 10, 31), Minute("03:30")));
        var (start, end) = clock.DayRange(new DateOnly(2027, 10, 31));
        Assert.Equal(TimeSpan.FromHours(25), end - start);
    }
}
