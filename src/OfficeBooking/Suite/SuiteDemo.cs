using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Suite;

/// <summary>Whether demo data is stored, and how many demo rows there are.</summary>
public sealed record DemoState(bool Present, int Items);

/// <summary>The answer of <c>GET</c>, <c>POST</c> and <c>DELETE /api/suite/demo</c> (integration contract 1).</summary>
public sealed record DemoResponse(int Contract, string App, DemoState Demo);

/// <summary>
/// The demo data of JSP-IT Business Suite: <c>GET</c> tells whether it is there (any role), <c>POST</c> adds one fresh set
/// and <c>DELETE</c> removes it (administrators). The checks are those of the summary and the feed.
/// </summary>
public static class SuiteDemo
{
    public const string Path = "/api/suite/demo";

    private const string Refusal = "Only administrators can add or remove the demo data.";

    public static void MapSuiteDemo(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, _, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return Answer(await DemoData.CountAsync(db, ct));
        }).AllowAnonymous();

        // POST /api/suite/demo?tz=Europe/Helsinki: the days are relative to today in the time zone (default: the organisation's).
        app.MapPost(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, BookingEvents events, TimeProvider time, IConfiguration configuration, string? tz, CancellationToken ct) =>
        {
            var (user, language, error) = await AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, ct);
            if (user is null)
            {
                return error;
            }
            if (SuiteFeed.ClockFor(tz, settings.Clock, time) is not { } clock)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: SuiteFeed.ZoneProblem);
            }

            // An earlier set goes first, so there is always exactly one.
            var (items, changed) = await DemoData.ReplaceAsync(dbFactory, user.Id, clock, language, ct);
            events.Publish(changed);
            return Answer(items);
        }).AllowAnonymous();

        app.MapDelete(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            BookingEvents events, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, _, error) = await AuthorizeAdminAsync(http, suite, accounts, configuration, Refusal, ct);
            if (user is null)
            {
                return error;
            }

            var (items, changed) = await DemoData.ClearAsync(dbFactory, ct);
            events.Publish(changed);
            return Answer(items);
        }).AllowAnonymous();
    }

    /// <summary>The checks of the suite endpoints, and the app's administrator role (from the access token).</summary>
    internal static async Task<(User? User, string Language, IResult Error)> AuthorizeAdminAsync(HttpContext http, SuiteSettings suite,
        AccountService accounts, IConfiguration configuration, string refusal, CancellationToken ct)
    {
        var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
        return user is { IsAdmin: false }
            ? (null, language, Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: refusal))
            : (user, language, error);
    }

    private static IResult Answer(int items) => Results.Json(new DemoResponse(1, SuiteSummary.App, new DemoState(items > 0, items)));
}
