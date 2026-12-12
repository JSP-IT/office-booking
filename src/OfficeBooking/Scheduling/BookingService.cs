using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OfficeBooking.Data;
using OfficeBooking.Domain;

namespace OfficeBooking.Scheduling;

/// <summary>The signed-in user on whose behalf an operation runs.</summary>
public sealed record Actor(int UserId, bool IsAdmin);

/// <summary>Why a booking cannot be made. Each value has a translation "booking.problem.{name}".</summary>
public enum BookingProblem
{
    None,
    NotFound,
    Forbidden,
    ResourceInactive,
    InvalidRange,
    NotOnGrid,
    NonexistentTime,
    InPast,
    Ended,
    TooFarAhead,
    Closed,
    OutsideOpeningHours,
    Unavailable,
    OverCapacity,
    TooLong,
    Overlap,
    InvalidOrganizer,
    InvalidTitle,
    SeriesTooLong,
    SeriesEmpty,
    VersionMismatch,
}

public sealed class BookingException(BookingProblem problem, string? detail = null)
    : Exception($"Booking rejected: {problem}{(detail is null ? "" : $" ({detail})")}")
{
    public BookingProblem Problem { get; } = problem;

    /// <summary>Extra information for the message, for example the reason of an unavailable period.</summary>
    public string? Detail { get; } = detail;
}

/// <summary>A booking as entered: a local date and local start and end minutes (0–1440) of that date.</summary>
public sealed record BookingRequest
{
    public int ResourceId { get; init; }

    public DateOnly Date { get; init; }

    public int StartMinute { get; init; }

    public int EndMinute { get; init; }

    public string Title { get; init; } = "";

    public string? Notes { get; init; }

    public int? Attendees { get; init; }

    public bool IsPrivate { get; init; }

    /// <summary>Another user to book for; administrators only. Null books for the actor.</summary>
    public int? OrganizerId { get; init; }

    /// <summary>The JSP-IT Business Suite app the booking comes from. Null keeps the stored source on a change.</summary>
    public BookingSource? Source { get; init; }

    /// <summary>The caller's Idempotency-Key of a new booking, kept with it for the actor; null for none.</summary>
    public IdempotencyKey? Idempotency { get; init; }

    /// <summary>
    /// The <see cref="Booking.Sequence"/> the caller last saw; a change or cancellation of a booking that has another one
    /// is refused with <see cref="BookingProblem.VersionMismatch"/>. Null for no check.
    /// </summary>
    public int? ExpectedSequence { get; init; }
}

/// <summary>Where a booking made by another JSP-IT Business Suite app comes from, for example a meeting.</summary>
public sealed record BookingSource(string App, string? Title, string? Url);

/// <summary>An Idempotency-Key and the fingerprint of the request that came with it.</summary>
public sealed record IdempotencyKey(string Key, string Fingerprint);

public sealed record OccurrenceCheck(DateOnly Date, DateTime? StartUtc, DateTime? EndUtc, BookingProblem Problem, string? Detail)
{
    public bool IsBookable => Problem == BookingProblem.None;
}

public enum CancelScope
{
    /// <summary>Only this booking.</summary>
    This,

    /// <summary>This booking and the later bookings of its series.</summary>
    ThisAndFollowing,
}

public enum BookingChange
{
    Created,
    Updated,
    Cancelled,
}

/// <summary>
/// Creates, changes and cancels bookings. Every rule is checked here, on the server, for every request:
/// permissions, the 15-minute grid, opening hours, unavailable periods, capacity, the booking window and overlaps.
/// Overlaps are also rejected by the database itself (a PostgreSQL exclusion constraint or SQLite triggers), so
/// two simultaneous requests for the same time can never both succeed.
/// </summary>
public sealed class BookingService(
    IDbContextFactory<BookingDbContext> dbFactory,
    SettingsService settings,
    BookingEvents events,
    IBookingNotifier notifier)
{
    public const int GridMinutes = 15;
    public const int TitleMaxLength = 150;
    public const int NotesMaxLength = 1000;

    public Task<Booking> CreateAsync(Actor actor, BookingRequest request, CancellationToken ct = default) =>
        RetryOnWriteConflictAsync(() => CreateOnceAsync(actor, request, ct), ct);

    private async Task<Booking> CreateOnceAsync(Actor actor, BookingRequest request, CancellationToken ct)
    {
        var title = CleanTitle(request.Title);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var organizerId = await ResolveOrganizerAsync(db, actor, request.OrganizerId, ct);
        var snapshot = settings.Current;

        Booking booking;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var resource = await db.Resources.FindAsync([request.ResourceId], ct) ?? throw new BookingException(BookingProblem.NotFound);
            var check = await CheckAsync(db, snapshot, resource, request.Date, request.StartMinute, request.EndMinute,
                request.Attendees, ignore: [], GapHandling.Reject, keepStartUtc: null, ct);
            ThrowIfProblem(check);

            booking = new Booking
            {
                ResourceId = resource.Id,
                OrganizerId = organizerId,
                Title = title,
                Notes = CleanNotes(request.Notes),
                Attendees = request.Attendees,
                IsPrivate = request.IsPrivate,
                StartUtc = check.StartUtc!.Value,
                EndUtc = check.EndUtc!.Value,
                SourceApp = request.Source?.App,
                SourceTitle = request.Source?.Title,
                SourceUrl = request.Source?.Url,
                SuiteKey = request.Idempotency?.Key,
                SuiteKeyOwnerId = request.Idempotency is null ? null : actor.UserId,
                SuiteFingerprint = request.Idempotency?.Fingerprint,
            };
            db.Bookings.Add(booking);
            await SaveAsync(db, ct);
            await tx.CommitAsync(ct);
        }

        Changed(BookingChange.Created, [booking.Id], [booking.ResourceId]);
        return booking;
    }

    /// <summary>Checks every date of a recurring booking without saving anything.</summary>
    public async Task<IReadOnlyList<OccurrenceCheck>> PreviewSeriesAsync(
        Actor actor, BookingRequest request, RecurrenceRequest rule, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await ResolveOrganizerAsync(db, actor, request.OrganizerId, ct);
        return await CheckSeriesAsync(db, settings.Current, request, rule, ct);
    }

    /// <summary>
    /// Creates the bookable dates of a recurring booking. Dates that cannot be booked are skipped when
    /// <paramref name="skipUnavailable"/> is true; otherwise nothing is created if any date has a problem.
    /// </summary>
    public Task<IReadOnlyList<Booking>> CreateSeriesAsync(
        Actor actor, BookingRequest request, RecurrenceRequest rule, bool skipUnavailable, CancellationToken ct = default) =>
        RetryOnWriteConflictAsync(() => CreateSeriesOnceAsync(actor, request, rule, skipUnavailable, ct), ct);

    private async Task<IReadOnlyList<Booking>> CreateSeriesOnceAsync(
        Actor actor, BookingRequest request, RecurrenceRequest rule, bool skipUnavailable, CancellationToken ct)
    {
        var title = CleanTitle(request.Title);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var organizerId = await ResolveOrganizerAsync(db, actor, request.OrganizerId, ct);
        var snapshot = settings.Current;

        var created = new List<Booking>();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var checks = await CheckSeriesAsync(db, snapshot, request, rule, ct);
            var problem = checks.FirstOrDefault(c => !c.IsBookable);
            if (problem is not null && !skipUnavailable)
            {
                throw new BookingException(problem.Problem, problem.Detail);
            }
            var bookable = checks.Where(c => c.IsBookable).ToList();
            if (bookable.Count == 0)
            {
                throw new BookingException(BookingProblem.SeriesEmpty);
            }

            var series = new BookingSeries
            {
                Frequency = rule.Frequency,
                Interval = rule.Interval,
                Weekdays = rule.Weekdays,
                UntilDate = rule.UntilDate,
            };
            db.BookingSeries.Add(series);
            foreach (var occurrence in bookable)
            {
                created.Add(new Booking
                {
                    ResourceId = request.ResourceId,
                    OrganizerId = organizerId,
                    Title = title,
                    Notes = CleanNotes(request.Notes),
                    Attendees = request.Attendees,
                    IsPrivate = request.IsPrivate,
                    StartUtc = occurrence.StartUtc!.Value,
                    EndUtc = occurrence.EndUtc!.Value,
                    Series = series,
                });
            }
            db.Bookings.AddRange(created);
            await SaveAsync(db, ct);
            await tx.CommitAsync(ct);
        }

        Changed(BookingChange.Created, created.Select(b => b.Id).ToList(), [request.ResourceId]);
        return created;
    }

    /// <summary>Changes a booking's resource, time or details. A booking that has started keeps its start.</summary>
    public Task<Booking> UpdateAsync(Actor actor, int bookingId, BookingRequest request, CancellationToken ct = default) =>
        RetryOnWriteConflictAsync(() => UpdateOnceAsync(actor, bookingId, request, ct), ct);

    private async Task<Booking> UpdateOnceAsync(Actor actor, int bookingId, BookingRequest request, CancellationToken ct)
    {
        var title = CleanTitle(request.Title);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var snapshot = settings.Current;
        int oldResourceId;

        Booking booking;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            booking = await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId, ct) ?? throw new BookingException(BookingProblem.NotFound);
            Authorize(actor, booking);
            if (request.ExpectedSequence is { } expected && expected != booking.Sequence)
            {
                throw new BookingException(BookingProblem.VersionMismatch);
            }
            if (!booking.IsActive || booking.EndUtc <= snapshot.Clock.UtcNow)
            {
                throw new BookingException(BookingProblem.Ended);
            }
            var organizerId = request.OrganizerId is null || !actor.IsAdmin
                ? booking.OrganizerId
                : await ResolveOrganizerAsync(db, actor, request.OrganizerId, ct);

            var resource = await db.Resources.FindAsync([request.ResourceId], ct) ?? throw new BookingException(BookingProblem.NotFound);
            var started = booking.StartUtc < snapshot.Clock.UtcNow;
            var check = await CheckAsync(db, snapshot, resource, request.Date, request.StartMinute, request.EndMinute,
                request.Attendees, ignore: [booking.Id], GapHandling.Reject, keepStartUtc: started ? booking.StartUtc : null, ct);
            ThrowIfProblem(check);
            if (started && (check.StartUtc != booking.StartUtc || resource.Id != booking.ResourceId))
            {
                throw new BookingException(BookingProblem.InPast);
            }

            oldResourceId = booking.ResourceId;
            booking.ResourceId = resource.Id;
            booking.OrganizerId = organizerId;
            booking.Title = title;
            booking.Notes = CleanNotes(request.Notes);
            booking.Attendees = request.Attendees;
            booking.IsPrivate = request.IsPrivate;
            booking.StartUtc = check.StartUtc!.Value;
            booking.EndUtc = check.EndUtc!.Value;
            if (request.Source is { } source)
            {
                (booking.SourceApp, booking.SourceTitle, booking.SourceUrl) = (source.App, source.Title, source.Url);
            }
            booking.Sequence++;
            booking.UpdatedUtc = snapshot.Clock.UtcNow;
            await SaveAsync(db, ct);
            await tx.CommitAsync(ct);
        }

        Changed(BookingChange.Updated, [booking.Id], [oldResourceId, booking.ResourceId]);
        return booking;
    }

    /// <summary>
    /// Cancels a booking, or a booking and the later bookings of its series. Returns the number cancelled. With
    /// <paramref name="expectedSequence"/>, a booking that has changed since is refused with
    /// <see cref="BookingProblem.VersionMismatch"/>.
    /// </summary>
    public async Task<int> CancelAsync(Actor actor, int bookingId, CancelScope scope = CancelScope.This, int? expectedSequence = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var now = settings.Clock.UtcNow;
        var booking = await db.Bookings.SingleOrDefaultAsync(b => b.Id == bookingId, ct) ?? throw new BookingException(BookingProblem.NotFound);
        Authorize(actor, booking);
        if (expectedSequence is { } expected && expected != booking.Sequence)
        {
            throw new BookingException(BookingProblem.VersionMismatch);
        }
        if (!booking.IsActive || booking.EndUtc <= now)
        {
            throw new BookingException(BookingProblem.Ended);
        }

        var targets = new List<Booking> { booking };
        if (scope == CancelScope.ThisAndFollowing && booking.SeriesId is { } seriesId)
        {
            targets.AddRange(await db.Bookings
                .Where(b => b.SeriesId == seriesId && b.Id != booking.Id && b.Status == BookingStatus.Active && b.StartUtc > booking.StartUtc)
                .Where(b => actor.IsAdmin || b.OrganizerId == actor.UserId)
                .ToListAsync(ct));
        }
        foreach (var target in targets)
        {
            target.Status = BookingStatus.Cancelled;
            target.CancelledUtc = now;
            target.CancelledById = actor.UserId;
            target.Sequence++;
            target.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);

        Changed(BookingChange.Cancelled, targets.Select(b => b.Id).ToList(), [booking.ResourceId]);
        return targets.Count;
    }

    /// <summary>Checks one booking time for a resource. Used by the forms to show problems before saving.</summary>
    public async Task<OccurrenceCheck> CheckAsync(BookingRequest request, int? ignoreBookingId = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var resource = await db.Resources.FindAsync([request.ResourceId], ct);
        if (resource is null)
        {
            return new OccurrenceCheck(request.Date, null, null, BookingProblem.NotFound, null);
        }
        return await CheckAsync(db, settings.Current, resource, request.Date, request.StartMinute, request.EndMinute,
            request.Attendees, ignoreBookingId is null ? [] : [ignoreBookingId.Value], GapHandling.Reject, keepStartUtc: null, ct);
    }

    private static async Task<IReadOnlyList<OccurrenceCheck>> CheckSeriesAsync(
        BookingDbContext db, SettingsService.Snapshot snapshot, BookingRequest request, RecurrenceRequest rule, CancellationToken ct)
    {
        if (rule.Interval is < 1 or > 4 || rule.UntilDate < request.Date
            || (rule.Frequency == RecurrenceFrequency.Weekly && rule.Weekdays == WeekdaySet.None))
        {
            throw new BookingException(BookingProblem.InvalidRange);
        }
        var resource = await db.Resources.FindAsync([request.ResourceId], ct) ?? throw new BookingException(BookingProblem.NotFound);
        var dates = Recurrence.Dates(request.Date, rule, day => snapshot.Hours[day].IsOpen)
            ?? throw new BookingException(BookingProblem.SeriesTooLong, Recurrence.MaxOccurrences.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var checks = new List<OccurrenceCheck>(dates.Count);
        foreach (var date in dates)
        {
            checks.Add(await CheckAsync(db, snapshot, resource, date, request.StartMinute, request.EndMinute,
                request.Attendees, ignore: [], GapHandling.ShiftForward, keepStartUtc: null, ct));
        }
        return checks;
    }

    private static async Task<OccurrenceCheck> CheckAsync(
        BookingDbContext db, SettingsService.Snapshot snapshot, Resource resource, DateOnly date, int startMinute, int endMinute,
        int? attendees, int[] ignore, GapHandling gap, DateTime? keepStartUtc, CancellationToken ct)
    {
        OccurrenceCheck Fail(BookingProblem problem, DateTime? start = null, DateTime? end = null, string? detail = null) =>
            new(date, start, end, problem, detail);

        if (startMinute < 0 || endMinute > 1440 || startMinute >= endMinute)
        {
            return Fail(BookingProblem.InvalidRange);
        }
        if (startMinute % GridMinutes != 0 || endMinute % GridMinutes != 0)
        {
            return Fail(BookingProblem.NotOnGrid);
        }
        var clock = snapshot.Clock;
        var start = clock.ToUtc(date, startMinute, gap);
        var end = clock.ToUtc(date, endMinute, gap);
        if (start is null || end is null || end <= start)
        {
            return Fail(BookingProblem.NonexistentTime);
        }
        if (!resource.IsActive)
        {
            return Fail(BookingProblem.ResourceInactive, start, end);
        }

        var hours = snapshot.HoursOn(date);
        if (!hours.IsOpen)
        {
            return Fail(BookingProblem.Closed, start, end);
        }
        if (startMinute < hours.OpensMinute || endMinute > hours.ClosesMinute)
        {
            return Fail(BookingProblem.OutsideOpeningHours, start, end);
        }

        // A booking may start in the current 15-minute slot, so that a room can be taken right away.
        var now = clock.UtcNow;
        var earliest = now.AddTicks(-(now.Ticks % TimeSpan.FromMinutes(GridMinutes).Ticks));
        if (start < earliest && start != keepStartUtc)
        {
            return Fail(BookingProblem.InPast, start, end);
        }
        if (end <= now)
        {
            return Fail(BookingProblem.InPast, start, end);
        }
        if (date > clock.Today.AddDays(snapshot.Settings.MaxDaysAhead))
        {
            return Fail(BookingProblem.TooFarAhead, start, end, snapshot.Settings.MaxDaysAhead.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (resource.MaxBookingMinutes is { } max && (endMinute - startMinute) > max)
        {
            return Fail(BookingProblem.TooLong, start, end, max.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (attendees is { } people && (people < 1 || people > resource.Capacity))
        {
            return Fail(BookingProblem.OverCapacity, start, end, resource.Capacity.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var s = start.Value;
        var e = end.Value;
        var unavailable = await db.UnavailablePeriods.AsNoTracking()
            .Where(p => (p.ResourceId == null || p.ResourceId == resource.Id) && p.StartUtc < e && s < p.EndUtc)
            .OrderBy(p => p.StartUtc)
            .FirstOrDefaultAsync(ct);
        if (unavailable is not null)
        {
            return Fail(BookingProblem.Unavailable, start, end, unavailable.Reason);
        }

        var overlap = await db.Bookings.AsNoTracking()
            .Where(b => b.ResourceId == resource.Id && b.Status == BookingStatus.Active && !ignore.Contains(b.Id) && b.StartUtc < e && s < b.EndUtc)
            .OrderBy(b => b.StartUtc)
            .FirstOrDefaultAsync(ct);
        if (overlap is not null)
        {
            var detail = $"{FormatMinute(clock.LocalMinute(overlap.StartUtc))}–{FormatMinute(clock.LocalMinute(overlap.EndUtc))}";
            return Fail(BookingProblem.Overlap, start, end, detail);
        }

        return new OccurrenceCheck(date, start, end, BookingProblem.None, null);
    }

    private static async Task<int> ResolveOrganizerAsync(BookingDbContext db, Actor actor, int? organizerId, CancellationToken ct)
    {
        if (organizerId is null || organizerId == actor.UserId)
        {
            return actor.UserId;
        }
        if (!actor.IsAdmin)
        {
            throw new BookingException(BookingProblem.Forbidden);
        }
        var exists = await db.Users.AnyAsync(u => u.Id == organizerId && u.IsActive, ct);
        return exists ? organizerId.Value : throw new BookingException(BookingProblem.InvalidOrganizer);
    }

    private static void Authorize(Actor actor, Booking booking)
    {
        if (!actor.IsAdmin && booking.OrganizerId != actor.UserId)
        {
            throw new BookingException(BookingProblem.Forbidden);
        }
    }

    private static void ThrowIfProblem(OccurrenceCheck check)
    {
        if (!check.IsBookable)
        {
            throw new BookingException(check.Problem, check.Detail);
        }
    }

    private static string CleanTitle(string? title)
    {
        var clean = (title ?? "").Trim();
        return clean.Length is 0 or > TitleMaxLength ? throw new BookingException(BookingProblem.InvalidTitle) : clean;
    }

    private static string? CleanNotes(string? notes)
    {
        var clean = notes?.Trim();
        if (clean?.Length > NotesMaxLength)
        {
            throw new BookingException(BookingProblem.InvalidRange);
        }
        return string.IsNullOrEmpty(clean) ? null : clean;
    }

    /// <summary>Saves, turning the database's overlap rejection into <see cref="BookingProblem.Overlap"/>.</summary>
    private static async Task SaveAsync(BookingDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsOverlapViolation(ex))
        {
            throw new BookingException(BookingProblem.Overlap);
        }
    }

    /// <summary>
    /// Runs a booking transaction again when PostgreSQL ends it as a deadlock or a serialization failure. Simultaneous
    /// requests for overlapping times can deadlock on the exclusion constraint; on the next attempt the checks see the
    /// booking that was saved and answer <see cref="BookingProblem.Overlap"/>, as for any other overlap.
    /// </summary>
    private static async Task<T> RetryOnWriteConflictAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        const int attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await work();
            }
            catch (Exception ex) when (attempt < attempts && IsWriteConflict(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25 * attempt), ct);
            }
        }
    }

    internal static bool IsWriteConflict(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure })
            {
                return true;
            }
        }
        return false;
    }

    internal static bool IsOverlapViolation(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case PostgresException pg when pg.SqlState == PostgresErrorCodes.ExclusionViolation:
                case SqliteException sqlite when sqlite.Message.Contains(BookingDbContext.OverlapConstraint, StringComparison.Ordinal):
                    return true;
            }
        }
        return false;
    }

    public static string FormatMinute(int minute) => $"{minute / 60:00}:{minute % 60:00}";

    private void Changed(BookingChange change, IReadOnlyList<int> bookingIds, IEnumerable<int> resourceIds)
    {
        events.Publish(resourceIds.Distinct().ToArray());
        notifier.Enqueue(change, bookingIds);
    }
}
