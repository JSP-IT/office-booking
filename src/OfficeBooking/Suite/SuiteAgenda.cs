using System.Globalization;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Suite;

/// <summary>The answer of <c>GET /api/suite/agenda</c> (integration contract 1).</summary>
public sealed record AgendaResponse(int Contract, string App, string From, string To, IReadOnlyList<FeedItem> Items);

/// <summary>
/// The person's agenda over a range of days, for the calendars of JSP-IT Business Suite: the same agenda items as in the
/// feed, with the same ids, for every day from <c>from</c> to <c>to</c>.
/// </summary>
public static class SuiteAgenda
{
    public const string Path = "/api/suite/agenda";
    public const int MaxItems = 500;
    public const int MaxDays = 92;

    /// <summary>
    /// The <c>scope</c> of the dashboard's "Today": what the app's own lists and numbers count now. Other values are
    /// ignored.
    /// </summary>
    public const string AllScope = "all";

    public static void MapSuiteAgenda(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, TimeProvider time, IConfiguration configuration, string? from, string? to, string? tz, string? scope, CancellationToken ct) =>
        {
            var (user, _, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            if (!TryGetRange(from, to, tz, settings.Clock, time, out var clock, out var first, out var last, out var problem))
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: problem);
            }

            var items = await ItemsAsync(user.Id, first, last, clock, dbFactory, suite.PublicUrl, scope == AllScope, ct);
            return Results.Json(new AgendaResponse(1, SuiteSummary.App, Day(first), Day(last), items));
        }).AllowAnonymous();

    /// <summary>
    /// The person's active bookings that overlap the days from <paramref name="first"/> to <paramref name="last"/>
    /// (inclusive) in the clock's time zone, as on the My bookings page and in the feed: employees and administrators
    /// alike get only their own bookings. Each booking appears once, with its own start and end; recurring bookings are
    /// stored as one booking per occurrence. With <paramref name="all"/> without the ended ones. At most 500, by their start.
    /// </summary>
    public static async Task<List<FeedItem>> ItemsAsync(int userId, DateOnly first, DateOnly last, OfficeClock clock,
        IDbContextFactory<BookingDbContext> dbFactory, string publicUrl, bool all, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(dbFactory);
        var start = clock.DayRange(first).Start;
        var end = clock.DayRange(last).End;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var agenda = await SuiteFeed.AgendaAsync(db, userId, start, end, clock, publicUrl, MaxItems, all, ct);
        return SuiteFeed.Sorted(agenda, MaxItems);
    }

    /// <summary>
    /// Reads the <c>from</c> and <c>to</c> (YYYY-MM-DD, both required, at most 92 days inclusive) and <c>tz</c> (an IANA
    /// time zone; without it the organisation's) parameters.
    /// </summary>
    public static bool TryGetRange(string? from, string? to, string? tz, OfficeClock office, TimeProvider time, out OfficeClock clock,
        out DateOnly first, out DateOnly last, out string problem)
    {
        ArgumentNullException.ThrowIfNull(office);
        clock = office;
        last = default;
        problem = "";
        if (!TryParse(from, out first) || !TryParse(to, out last))
        {
            problem = "from and to are required, as dates in the form YYYY-MM-DD.";
            return false;
        }
        if (last < first)
        {
            problem = "to must not be before from.";
            return false;
        }
        if (last.DayNumber - first.DayNumber + 1 > MaxDays)
        {
            problem = $"The range can have at most {MaxDays.ToString(CultureInfo.InvariantCulture)} days.";
            return false;
        }
        if (SuiteFeed.ClockFor(tz, office, time) is not { } requested)
        {
            problem = SuiteFeed.ZoneProblem;
            return false;
        }
        clock = requested;
        return true;
    }

    private static bool TryParse(string? value, out DateOnly day) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
