using Microsoft.EntityFrameworkCore;
using Npgsql;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

public sealed class ConcurrencyTests : IAsyncLifetime
{
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    [Fact]
    public async Task Only_one_of_many_simultaneous_requests_for_the_same_time_succeeds()
    {
        var room = await app.ResourceAsync("Spruce");
        var users = new List<User>();
        for (var i = 0; i < 8; i++)
        {
            users.Add(await app.UserAsync($"User{i}"));
        }

        var attempts = users.Select(u => Task.Run(async () =>
        {
            try
            {
                await app.Bookings.CreateAsync(As(u), Request(room, Monday.AddDays(1), "09:00", "10:00"));
                return BookingProblem.None;
            }
            catch (BookingException ex)
            {
                return ex.Problem;
            }
        })).ToList();
        var results = await Task.WhenAll(attempts);

        Assert.Single(results, r => r == BookingProblem.None);
        Assert.All(results.Where(r => r != BookingProblem.None), r => Assert.Equal(BookingProblem.Overlap, r));
        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(1, await db.Bookings.CountAsync(b => b.ResourceId == room.Id));
    }

    [Fact]
    public void Deadlocks_and_serialization_failures_are_retried_but_other_errors_are_not()
    {
        static PostgresException Postgres(string sqlState) => new("test", "ERROR", "ERROR", sqlState);

        Assert.True(BookingService.IsWriteConflict(Postgres(PostgresErrorCodes.DeadlockDetected)));
        Assert.True(BookingService.IsWriteConflict(
            new DbUpdateException("save", new InvalidOperationException("transient", Postgres(PostgresErrorCodes.SerializationFailure)))));
        Assert.False(BookingService.IsWriteConflict(Postgres(PostgresErrorCodes.ExclusionViolation)));
        Assert.False(BookingService.IsWriteConflict(new DbUpdateException("save")));
    }

    [Fact]
    public async Task The_database_rejects_overlapping_rows_even_without_the_service_checks()
    {
        var room = await app.ResourceAsync("Spruce");
        var user = await app.UserAsync("Emma");
        var start = new DateTime(2027, 3, 23, 7, 0, 0, DateTimeKind.Utc);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            db.Bookings.Add(new Booking { ResourceId = room.Id, OrganizerId = user.Id, Title = "First", StartUtc = start, EndUtc = start.AddHours(1) });
            await db.SaveChangesAsync();
        }

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            db.Bookings.Add(new Booking { ResourceId = room.Id, OrganizerId = user.Id, Title = "Second", StartUtc = start.AddMinutes(30), EndUtc = start.AddHours(2) });
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.True(BookingService.IsOverlapViolation(ex));
        }

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            // A cancelled booking does not block the time, and back-to-back rows are fine.
            db.Bookings.Add(new Booking
            {
                ResourceId = room.Id,
                OrganizerId = user.Id,
                Title = "Cancelled",
                StartUtc = start,
                EndUtc = start.AddHours(1),
                Status = BookingStatus.Cancelled,
            });
            db.Bookings.Add(new Booking { ResourceId = room.Id, OrganizerId = user.Id, Title = "Next", StartUtc = start.AddHours(1), EndUtc = start.AddHours(2) });
            await db.SaveChangesAsync();
        }

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var next = await db.Bookings.SingleAsync(b => b.Title == "Next");
            next.StartUtc = start.AddMinutes(45);
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.True(BookingService.IsOverlapViolation(ex));
        }

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var cancelled = await db.Bookings.SingleAsync(b => b.Title == "Cancelled");
            cancelled.Status = BookingStatus.Active;
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.True(BookingService.IsOverlapViolation(ex));
        }
    }
}
