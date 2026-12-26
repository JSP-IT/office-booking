using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Suite;

/// <summary>One item of the JSP-IT Business Suite dashboard's "Today" feed.</summary>
public sealed record FeedItem(
    string Id,
    string Kind,
    string Time,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? End,
    bool AllDay,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail,
    string Tone,
    string Url,
    bool Mine);

/// <summary>The answer of <c>GET /api/suite/feed</c> (integration contract 1).</summary>
public sealed record FeedResponse(int Contract, string App, string Date, IReadOnlyList<FeedItem> Items);

public static class SuiteFeed
{
    public const string Path = "/api/suite/feed";
    public const int MaxItems = 50;
    public const int MaxTitle = 160;
    public const int MaxDetail = 200;

    /// <summary>The answer to a <c>tz</c> parameter that is not an IANA time zone.</summary>
    public const string ZoneProblem = "tz must be an IANA time zone, such as Europe/Helsinki.";

    public static void MapSuiteFeed(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, TimeProvider time, IConfiguration configuration, string? date, string? tz, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            if (!TryGetDay(date, tz, settings.Clock, time, out var clock, out var day, out var problem))
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: problem);
            }

            var items = await ItemsAsync(user.Id, day, clock, dbFactory, language, suite.PublicUrl, ct);
            return Results.Json(new FeedResponse(1, SuiteSummary.App, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), items));
        }).AllowAnonymous();

    /// <summary>
    /// The person's day, as on the My bookings page: employees and administrators alike get only their own bookings.
    /// Agenda: the person's active bookings on the day that have not ended, with the resource as the detail. Activity: the person's bookings
    /// that someone else (an administrator) cancelled during the day, up to now, with who cancelled them.
    /// </summary>
    public static async Task<List<FeedItem>> ItemsAsync(int userId, DateOnly day, OfficeClock clock, IDbContextFactory<BookingDbContext> dbFactory,
        string language, string publicUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(dbFactory);
        var (start, end) = clock.DayRange(day);
        var now = clock.UtcNow;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var agenda = await AgendaAsync(db, userId, start, end, clock, publicUrl, MaxItems, all: true, ct);
        var cancelled = await db.Bookings.AsNoTracking().Include(b => b.Resource).Include(b => b.CancelledBy)
            .Where(b => b.OrganizerId == userId && b.Status == BookingStatus.Cancelled && b.CancelledById != userId
                && b.CancelledUtc >= start && b.CancelledUtc < end && b.CancelledUtc <= now)
            .OrderBy(b => b.CancelledUtc).ThenBy(b => b.Id)
            .Take(MaxItems)
            .ToListAsync(ct);

        var activity = cancelled.Select(b => (At: b.CancelledUtc!.Value, Item: new FeedItem(
            $"booking:{b.Id.ToString(CultureInfo.InvariantCulture)}:cancelled",
            "activity",
            Rfc3339(b.CancelledUtc!.Value, clock.Zone),
            null,
            false,
            Limit(Text.Format(language, "suite.feed_cancelled", b.Title), MaxTitle),
            Limit(CancelledDetail(b, clock, language), MaxDetail),
            "warning",
            BookingUrl(publicUrl, b),
            Mine: true)));

        return Sorted(agenda.Concat(activity), MaxItems);
    }

    /// <summary>
    /// The person's active bookings that overlap the UTC range [start, end), as timed agenda items with their own start
    /// and end and the resource as the detail, linked to the booking: at most <paramref name="max"/>, the earliest first.
    /// With <paramref name="all"/> (<c>scope=all</c>) only the bookings that have not ended, as the My bookings page and
    /// the summary count them; without it also the ended ones, for calendars. The feed (one day) and the agenda (a range of
    /// days) share them, so a booking has the same id in both. Every item is the person's own, for administrators too.
    /// </summary>
    public static async Task<List<(DateTime At, FeedItem Item)>> AgendaAsync(BookingDbContext db, int userId, DateTime start, DateTime end,
        OfficeClock clock, string publicUrl, int max, bool all, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        var own = all
            ? CalendarService.Upcoming(db, userId, clock.UtcNow)
            : db.Bookings.AsNoTracking().Where(b => b.OrganizerId == userId && b.Status == BookingStatus.Active);
        var bookings = await own.Include(b => b.Resource)
            .Where(b => b.StartUtc < end && b.EndUtc > start)
            .OrderBy(b => b.StartUtc).ThenBy(b => b.Id)
            .Take(max)
            .ToListAsync(ct);
        return [.. bookings.Select(b => (b.StartUtc, new FeedItem(
            $"booking:{b.Id.ToString(CultureInfo.InvariantCulture)}",
            "agenda",
            Rfc3339(b.StartUtc, clock.Zone),
            Rfc3339(b.EndUtc, clock.Zone),
            false,
            Limit(b.Title, MaxTitle),
            Limit(b.Resource.Name, MaxDetail),
            "neutral",
            BookingUrl(publicUrl, b),
            Mine: true)))];
    }

    /// <summary>
    /// The items by their instant, not by the text (the offset can change during the day), then by id; at most
    /// <paramref name="max"/>.
    /// </summary>
    public static List<FeedItem> Sorted(IEnumerable<(DateTime At, FeedItem Item)> items, int max) =>
        [.. items.OrderBy(e => e.At).ThenBy(e => e.Item.Id, StringComparer.Ordinal).Take(max).Select(e => e.Item)];

    /// <summary>The address of the booking's page.</summary>
    public static string BookingUrl(string publicUrl, Booking booking)
    {
        ArgumentNullException.ThrowIfNull(booking);
        return $"{publicUrl}/bookings/{booking.Id.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>"Spruce, 22 Mar 2027 09:00 · cancelled by Helen": the resource, the booking's start and who cancelled it.</summary>
    public static string CancelledDetail(Booking booking, OfficeClock clock, string language)
    {
        ArgumentNullException.ThrowIfNull(booking);
        ArgumentNullException.ThrowIfNull(clock);
        var local = clock.ToLocal(booking.StartUtc);
        var date = DateOnly.FromDateTime(local).ToString(Text.Normalize(language) == "fi" ? "d.M.yyyy" : "d MMM yyyy", Text.Culture(language));
        var when = Formats.Time(local);
        return booking.CancelledBy is { } by
            ? Text.Format(language, "suite.feed_cancelled_by", booking.Resource.Name, date, when, by.Name)
            : Text.Format(language, "suite.feed_cancelled_detail", booking.Resource.Name, date, when);
    }

    /// <summary>
    /// Reads the <c>date</c> (YYYY-MM-DD) and <c>tz</c> (an IANA time zone) parameters. Without them the day is today in
    /// the organisation's time zone (Settings). Gives the clock of the time zone that defines the day.
    /// </summary>
    public static bool TryGetDay(string? date, string? tz, OfficeClock office, TimeProvider time, out OfficeClock clock, out DateOnly day,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(office);
        clock = office;
        day = default;
        problem = "";
        if (ClockFor(tz, office, time) is not { } requested)
        {
            problem = ZoneProblem;
            return false;
        }
        clock = requested;

        if (string.IsNullOrEmpty(date))
        {
            day = clock.Today;
            return true;
        }
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
        {
            problem = "date must be a date in the form YYYY-MM-DD.";
            return false;
        }
        return true;
    }

    /// <summary>
    /// The clock of the <c>tz</c> parameter (an IANA time zone), or the organisation's clock without it; null for a
    /// time zone that is not known.
    /// </summary>
    public static OfficeClock? ClockFor(string? tz, OfficeClock office, TimeProvider time) =>
        string.IsNullOrEmpty(tz) ? office : FindZone(tz) is { } zone ? new OfficeClock(zone, time) : null;

    /// <summary>An IANA time zone of the system by its id, or null.</summary>
    public static TimeZoneInfo? FindZone(string id) =>
        id.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && zone.HasIanaId ? zone : null;

    /// <summary>A UTC instant in the time zone as RFC 3339 with the offset, to the second: <c>2026-12-07T10:00:00+02:00</c>.</summary>
    public static string Rfc3339(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), zone)
            .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>The text cut to at most the given number of characters, with an ellipsis when cut.</summary>
    public static string Limit(string text, int max)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= max)
        {
            return text;
        }
        var cut = max - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }
        return text[..cut].TrimEnd() + "…";
    }
}
