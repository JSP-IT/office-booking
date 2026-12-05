using Microsoft.Extensions.Logging.Abstractions;
using OfficeBooking.Auth;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

public sealed class CancellationAndPermissionTests : IAsyncLifetime
{
    private TestApp app = null!;
    private User emma = null!;
    private User oliver = null!;
    private User admin = null!;
    private Resource room = null!;
    private static readonly DateOnly Tuesday = Monday.AddDays(1);

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        emma = await app.UserAsync("Emma");
        oliver = await app.UserAsync("Oliver");
        admin = await app.UserAsync("Helen", UserRole.Admin);
        room = await app.ResourceAsync("Spruce");
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Cancelling_frees_the_time_and_notifies()
    {
        var booking = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        Assert.Equal(1, await app.Bookings.CancelAsync(As(emma), booking.Id));

        await app.Bookings.CreateAsync(As(oliver), Request(room, Tuesday, "09:00", "10:00"));
        Assert.Contains(app.Notifier.Changes, c => c.Change == BookingChange.Cancelled && c.Ids.SequenceEqual([booking.Id]));
        var details = await app.Calendar.BookingAsync(As(emma), booking.Id);
        Assert.Equal(BookingStatus.Cancelled, details!.Status);
        Assert.Equal(emma.Id, details.CancelledById);
    }

    [Fact]
    public async Task A_cancelled_or_ended_booking_cannot_be_cancelled_or_changed_again()
    {
        var booking = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));
        await app.Bookings.CancelAsync(As(emma), booking.Id);

        var again = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.CancelAsync(As(emma), booking.Id));
        Assert.Equal(BookingProblem.Ended, again.Problem);

        var later = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "11:00", "12:00"));
        app.Time.Now = StartTime.AddDays(2);
        var ended = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.UpdateAsync(As(emma), later.Id, Request(room, Tuesday, "11:00", "13:00")));
        Assert.Equal(BookingProblem.Ended, ended.Problem);
    }

    [Fact]
    public async Task Cancelling_this_and_following_keeps_earlier_bookings_of_the_series()
    {
        var rule = new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekdaySet.Tuesday, Tuesday.AddDays(21));
        var series = await app.Bookings.CreateSeriesAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"), rule, skipUnavailable: false);

        var count = await app.Bookings.CancelAsync(As(emma), series[2].Id, CancelScope.ThisAndFollowing);

        Assert.Equal(2, count);
        var upcoming = await app.Calendar.MyBookingsAsync(As(emma), upcoming: true);
        Assert.Equal([series[0].Id, series[1].Id], upcoming.Select(b => b.Id));
    }

    [Fact]
    public async Task Employees_cannot_change_or_cancel_bookings_of_others_but_admins_can()
    {
        var booking = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        var cancel = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.CancelAsync(As(oliver), booking.Id));
        var update = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.UpdateAsync(As(oliver), booking.Id, Request(room, Tuesday, "10:00", "11:00")));
        Assert.Equal(BookingProblem.Forbidden, cancel.Problem);
        Assert.Equal(BookingProblem.Forbidden, update.Problem);
        Assert.Null(await app.Calendar.BookingAsync(As(oliver), booking.Id));

        await app.Bookings.UpdateAsync(As(admin), booking.Id, Request(room, Tuesday, "10:00", "11:00"));
        Assert.Equal(1, await app.Bookings.CancelAsync(As(admin), booking.Id));
    }

    [Fact]
    public async Task Only_admins_can_book_for_someone_else()
    {
        var forOliver = Request(room, Tuesday, "09:00", "10:00") with { OrganizerId = oliver.Id };

        var ex = await Assert.ThrowsAsync<BookingException>(() => app.Bookings.CreateAsync(As(emma), forOliver));
        Assert.Equal(BookingProblem.Forbidden, ex.Problem);

        var booking = await app.Bookings.CreateAsync(As(admin), forOliver);
        Assert.Equal(oliver.Id, booking.OrganizerId);
    }

    [Fact]
    public async Task Private_bookings_and_names_are_hidden_from_other_employees()
    {
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00", "Salary review") with { IsPrivate = true });
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "11:00", "12:00", "Team meeting"));
        await app.Admin.SaveSettingsAsync(new Settings { TimeZoneId = "Europe/Helsinki", ShowOrganizerNames = false, MaxDaysAhead = 180, RetentionDays = 365 });

        var seenByOliver = await app.Calendar.EntriesAsync(As(oliver), Tuesday, Tuesday.AddDays(1));
        var seenByAdmin = await app.Calendar.EntriesAsync(As(admin), Tuesday, Tuesday.AddDays(1));

        Assert.Equal([null, "Team meeting"], seenByOliver.Select(e => e.Title));
        Assert.All(seenByOliver, e => Assert.Null(e.OrganizerName));
        Assert.All(seenByOliver, e => Assert.False(e.CanEdit));
        Assert.Equal(["Salary review", "Team meeting"], seenByAdmin.Select(e => e.Title));
        Assert.All(seenByAdmin, e => Assert.Equal("Emma", e.OrganizerName));
    }

    [Fact]
    public async Task Admins_cannot_lock_themselves_out_and_one_admin_always_remains()
    {
        var self = await Assert.ThrowsAsync<AdminException>(() => app.Admin.SaveUserAsync(As(admin), admin.Id,
            new UserForm { Name = "Helen", Email = admin.Email, Role = UserRole.Employee }));
        Assert.Equal("self", self.Key);
        Assert.Equal("self", (await Assert.ThrowsAsync<AdminException>(() => app.Admin.DeleteUserAsync(As(admin), admin.Id))).Key);

        var other = await app.UserAsync("Owen", UserRole.Admin);
        await app.Admin.SaveUserAsync(As(other), admin.Id, new UserForm { Name = "Helen", Email = admin.Email, Role = UserRole.Employee });
        var demoted = await app.Accounts.GetAsync(admin.Id);
        Assert.Equal(UserRole.Employee, demoted!.Role);
        Assert.NotEqual(admin.SecurityStamp, demoted.SecurityStamp);
    }

    [Fact]
    public async Task Deleting_a_user_deletes_their_bookings()
    {
        await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));

        await app.Admin.DeleteUserAsync(As(admin), emma.Id);

        Assert.Null(await app.Accounts.GetAsync(emma.Id));
        Assert.Empty(await app.Calendar.EntriesAsync(As(admin), Tuesday, Tuesday.AddDays(1)));
    }

    [Fact]
    public async Task Sign_in_locks_the_account_after_repeated_failures()
    {
        for (var i = 0; i < AccountService.MaxFailedLogins; i++)
        {
            Assert.Equal(LoginOutcome.Invalid, (await app.Accounts.LoginAsync(emma.Email, "wrong-password")).Outcome);
        }

        Assert.Equal(LoginOutcome.Locked, (await app.Accounts.LoginAsync(emma.Email, "correct-horse-battery")).Outcome);
        app.Time.Now = StartTime.Add(AccountService.LockoutDuration).AddMinutes(1);
        Assert.Equal(LoginOutcome.Success, (await app.Accounts.LoginAsync(" EMMA@example.com ", "correct-horse-battery")).Outcome);
    }

    [Fact]
    public async Task Changing_the_password_ends_other_sessions()
    {
        var session = AccountService.Principal((await app.Accounts.GetAsync(emma.Id))!);
        Assert.NotNull(await app.Accounts.ValidateAsync(session));

        Assert.Null(await app.Accounts.ChangePasswordAsync(emma.Id, "wrong-password", "new-password-123"));
        var changed = await app.Accounts.ChangePasswordAsync(emma.Id, "correct-horse-battery", "new-password-123");

        Assert.NotNull(changed);
        Assert.Null(await app.Accounts.ValidateAsync(session));
        Assert.NotNull(await app.Accounts.ValidateAsync(AccountService.Principal(changed)));
    }

    [Fact]
    public async Task Retention_deletes_old_bookings_only()
    {
        var old = await app.Bookings.CreateAsync(As(emma), Request(room, Tuesday, "09:00", "10:00"));
        var recent = await app.Bookings.CreateAsync(As(emma), Request(room, Monday.AddDays(100), "09:00", "10:00"));
        app.Time.Now = StartTime.AddDays(370);

        var deleted = await new RetentionService(app.Db, app.Settings, NullLogger<RetentionService>.Instance).PurgeAsync();

        Assert.True(deleted >= 1);
        Assert.Null(await app.Calendar.BookingAsync(As(admin), old.Id));
        Assert.NotNull(await app.Calendar.BookingAsync(As(admin), recent.Id));
    }
}
