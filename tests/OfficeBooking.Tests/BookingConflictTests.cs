using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

public sealed class BookingConflictTests : IAsyncLifetime
{
    private TestApp app = null!;
    private User emma = null!;
    private User oliver = null!;
    private Resource room = null!;
    private static readonly DateOnly Tuesday = Monday.AddDays(1);

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        emma = await app.UserAsync("Emma");
        oliver = await app.UserAsync("Oliver");
        room = await app.ResourceAsync("Spruce", capacity: 6, maxMinutes: 240);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private static async Task<BookingProblem> ProblemAsync(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<BookingException>(action);
        return ex.Problem;
    }

    [Fact]
    public async Task Stores_the_local_time_as_utc()
    {
        var booking = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        Assert.Equal(new DateTime(2027, 3, 23, 7, 0, 0, DateTimeKind.Utc), booking.StartUtc);
        Assert.Equal(new DateTime(2027, 3, 23, 8, 0, 0, DateTimeKind.Utc), booking.EndUtc);
        Assert.Equal(emma.Id, booking.OrganizerId);
    }

    [Theory]
    [InlineData("09:00", "10:00")]
    [InlineData("08:30", "09:15")]
    [InlineData("09:45", "11:00")]
    [InlineData("09:15", "09:30")]
    [InlineData("08:00", "12:00")]
    public async Task Rejects_an_overlapping_booking(string start, string end)
    {
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        var problem = await ProblemAsync(() => app.Bookings.CreateAsync(As(oliver), Request(room, Tuesday, start, end)));

        Assert.Equal(BookingProblem.Overlap, problem);
    }

    [Fact]
    public async Task Allows_back_to_back_bookings()
    {
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        await app.Bookings.CreateAsync(As(oliver), Request(room, Tuesday, "10:00", "11:00"));
        await app.Bookings.CreateAsync(As(oliver), Request(room, Tuesday, "08:00", "09:00"));
    }

    [Fact]
    public async Task Allows_the_same_time_in_another_resource()
    {
        var other = await app.ResourceAsync("Pine");
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        await app.Bookings.CreateAsync(As(oliver), Request(other, Tuesday, "09:00", "10:00"));
    }

    [Fact]
    public async Task Rejects_moving_a_booking_onto_another()
    {
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));
        var mine = await app.Bookings.CreateAsync(As(oliver), Request(room, Tuesday, "11:00", "12:00"));

        var problem = await ProblemAsync(() => app.Bookings.UpdateAsync(As(oliver), mine.Id, Request(room, Tuesday, "09:30", "10:30")));

        Assert.Equal(BookingProblem.Overlap, problem);
    }

    [Fact]
    public async Task A_booking_can_be_extended_over_its_own_time()
    {
        var booking = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        var updated = await app.Bookings.UpdateAsync(As(emma), booking.Id, Request(room, Tuesday, "09:00", "11:00", "Longer"));

        Assert.Equal("Longer", updated.Title);
        Assert.Equal(1, updated.Sequence);
    }

    [Theory]
    [InlineData("06:00", "07:30", BookingProblem.OutsideOpeningHours)]
    [InlineData("17:00", "18:15", BookingProblem.OutsideOpeningHours)]
    [InlineData("09:10", "10:00", BookingProblem.NotOnGrid)]
    [InlineData("10:00", "10:00", BookingProblem.InvalidRange)]
    [InlineData("11:00", "10:00", BookingProblem.InvalidRange)]
    [InlineData("09:00", "13:15", BookingProblem.TooLong)]
    public async Task Rejects_invalid_times(string start, string end, BookingProblem expected)
    {
        var problem = await ProblemAsync(() => app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, start, end)));

        Assert.Equal(expected, problem);
    }

    [Fact]
    public async Task Rejects_closed_days_past_times_and_dates_too_far_ahead()
    {
        Assert.Equal(BookingProblem.Closed,
            await ProblemAsync(() => app.Bookings.CreateAsync(As(emma), Request(room, Monday.AddDays(5), "09:00", "10:00"))));
        Assert.Equal(BookingProblem.InPast,
            await ProblemAsync(() => app.Bookings.CreateAsync(As(emma), Request(room, Monday, "07:00", "08:00"))));
        Assert.Equal(BookingProblem.TooFarAhead,
            await ProblemAsync(() => app.Bookings.CreateAsync(As(emma), Request(room, Monday.AddDays(400), "09:00", "10:00"))));
    }

    [Fact]
    public async Task Rejects_more_attendees_than_the_capacity()
    {
        var request = Request(room, Tuesday, "09:00", "10:00") with { Attendees = 7 };

        var ex = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.CreateAsync(As(emma), request));

        Assert.Equal(BookingProblem.OverCapacity, ex.Problem);
        Assert.Equal("6", ex.Detail);
    }

    [Fact]
    public async Task Rejects_times_in_an_unavailable_period()
    {
        var admin = await app.UserAsync("Helen", UserRole.Admin);
        await app.Admin.AddPeriodAsync(As(admin), new PeriodForm
        {
            ResourceId = room.Id,
            StartDate = Tuesday,
            StartMinute = Minute("12:00"),
            EndDate = Tuesday,
            EndMinute = Minute("16:00"),
            Reason = "Maintenance",
        });

        var ex = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "15:00", "16:30")));

        Assert.Equal(BookingProblem.Unavailable, ex.Problem);
        Assert.Equal("Maintenance", ex.Detail);
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "16:00", "17:00"));
    }

    [Fact]
    public async Task An_office_wide_period_cancels_overlapping_bookings_when_asked()
    {
        var admin = await app.UserAsync("Helen", UserRole.Admin);
        var booking = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));
        var form = new PeriodForm
        {
            StartDate = Tuesday,
            StartMinute = 0,
            EndDate = Tuesday.AddDays(1),
            EndMinute = 0,
            Reason = "Holiday",
            CancelBookings = true,
        };

        Assert.Single(await app.Admin.OverlappingBookingsAsync(form));
        var cancelled = await app.Admin.AddPeriodAsync(As(admin), form);

        Assert.Equal(1, cancelled);
        Assert.Null((await app.Calendar.EntriesAsync(As(emma), Tuesday, Tuesday.AddDays(1))).SingleOrDefault(e => e.Kind == EntryKind.Booking));
        Assert.Contains(app.Notifier.Changes, c => c.Change == BookingChange.Cancelled && c.Ids.Contains(booking.Id));
    }

    [Fact]
    public async Task Inactive_resources_cannot_be_booked()
    {
        await app.Admin.SaveResourceAsync(room.Id, new ResourceForm { Name = room.Name, Capacity = 6, IsActive = false });

        var problem = await ProblemAsync(() => app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00")));

        Assert.Equal(BookingProblem.ResourceInactive, problem);
    }

    [Fact]
    public async Task Availability_search_shows_free_and_booked_resources()
    {
        var pine = await app.ResourceAsync("Pine", capacity: 4);
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        var results = await app.Calendar.FindAsync(new FindQuery { Date = Tuesday, StartMinute = Minute("09:30"), EndMinute = Minute("10:30") });

        Assert.Equal(Availability.Busy, results.Single(r => r.Resource.Id == room.Id).Status);
        Assert.Equal(Minute("10:00"), results.Single(r => r.Resource.Id == room.Id).FreeFromMinute);
        Assert.Equal(Availability.Available, results.Single(r => r.Resource.Id == pine.Id).Status);

        var big = await app.Calendar.FindAsync(new FindQuery { Date = Tuesday, StartMinute = Minute("09:30"), EndMinute = Minute("10:30"), MinCapacity = 5 });
        Assert.DoesNotContain(big, r => r.Resource.Id == pine.Id);
    }
}
