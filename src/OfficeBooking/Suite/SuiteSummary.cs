using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Suite;

/// <summary>One number on the JSP-IT Business Suite dashboard.</summary>
public sealed record SummaryItem(string Id, string Label, int Value, string Tone, string Url);

/// <summary>The answer of <c>GET /api/suite/summary</c> (integration contract 1).</summary>
public sealed record SummaryResponse(int Contract, string App, IReadOnlyList<SummaryItem> Items);

/// <summary>The counts of the suite summary, before they get their labels and addresses.</summary>
public sealed record SummaryCounts(int BookingsToday, int Upcoming7Days, int FreeNow);

public static class SuiteSummary
{
    public const string Path = "/api/suite/summary";
    public const string App = "office-booking";

    public static void MapSuiteSummary(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, CalendarService calendar, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }

            var counts = await CountAsync(user.Id, dbFactory, settings, calendar, ct);
            return Results.Json(new SummaryResponse(1, App, Items(counts, language, suite.PublicUrl)));
        }).AllowAnonymous();

    /// <summary>
    /// The checks of every suite endpoint (integration contract 1): 404 when single sign-on is off, 401 with
    /// <c>WWW-Authenticate: Bearer</c> for a missing or invalid access token, 503 when the provider cannot be reached and
    /// 403 for a person without a role or with a deactivated user. Otherwise returns the person's user, who may have just
    /// been created, and the language of the labels from Accept-Language. The answers are never cached.
    /// </summary>
    public static async Task<(User? User, string Language, IResult Error)> AuthorizeAsync(HttpContext http, SuiteSettings suite,
        AccountService accounts, IConfiguration configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(configuration);

        // Plain API answers: no friendly error pages instead of the status codes.
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }
        if (!suite.Enabled)
        {
            return Refuse(Results.NotFound());
        }

        http.Response.Headers.CacheControl = "no-store";
        var result = await http.AuthenticateAsync(SingleSignOn.BearerScheme);
        if (!result.Succeeded)
        {
            if (result.Failure is not null && SingleSignOn.IsUnavailable(result.Failure))
            {
                return Refuse(Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The single sign-on provider is not reachable."));
            }
            http.Response.Headers.WWWAuthenticate = result.None ? "Bearer" : "Bearer error=\"invalid_token\"";
            return Refuse(Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: result.None ? "A bearer token is required." : "The token is not valid."));
        }

        var identity = SsoIdentity.FromClaims(result.Principal, suite.ClientId);
        if (identity is null)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            return Refuse(Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The token has no subject."));
        }

        var defaultLanguage = configuration["App:DefaultLanguage"] ?? "fi";
        var language = SingleSignOn.Language(http.Request.Headers.AcceptLanguage.ToString(), defaultLanguage);

        // The role comes from the access token; a new user may be created, as at a sign-in.
        var (user, _, _) = await SingleSignOn.ResolveAsync(accounts, identity, language, signIn: false, ct);
        if (user is null)
        {
            return Refuse(Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "No access to this app."));
        }
        return (user, language, Results.Empty);

        static (User?, string, IResult) Refuse(IResult error) => (null, "fi", error);
    }

    /// <summary>
    /// The person's own active bookings that have not ended, today and in the next seven days, and the resources free
    /// right now. Employees and administrators alike count only their own bookings, by the rule of the My bookings page and of
    /// the agenda with <c>scope=all</c> (<see cref="CalendarService.Upcoming"/>).
    /// </summary>
    public static async Task<SummaryCounts> CountAsync(int userId, IDbContextFactory<BookingDbContext> dbFactory, SettingsService settings,
        CalendarService calendar, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(calendar);
        var clock = settings.Clock;
        var now = clock.UtcNow;
        var today = clock.Today;
        var endOfToday = clock.DayRange(today).End;
        var weekAhead = now.AddDays(7);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var own = CalendarService.Upcoming(db, userId, now);
        var bookingsToday = await own.CountAsync(b => b.StartUtc < endOfToday, ct);
        var upcoming = await own.CountAsync(b => b.StartUtc < weekAhead, ct);

        var minute = clock.LocalMinute(now);
        var free = await calendar.FindAsync(new FindQuery { Date = today, StartMinute = minute, EndMinute = Math.Min(minute + 1, 1440) }, ct);
        return new SummaryCounts(bookingsToday, upcoming, free.Count(r => r.Status == Availability.Available));
    }

    public static List<SummaryItem> Items(SummaryCounts counts, string language, string publicUrl)
    {
        ArgumentNullException.ThrowIfNull(counts);
        SummaryItem Item(string id, string labelKey, int value, string tone, string path) =>
            new(id, Text.Get(language, labelKey), value, value == 0 ? "neutral" : tone, publicUrl + path);

        return
        [
            Item("bookings_today", "suite.bookings_today", counts.BookingsToday, "neutral", "/bookings"),
            Item("upcoming_7_days", "suite.upcoming_7_days", counts.Upcoming7Days, "neutral", "/bookings"),
            Item("free_now", "suite.free_now", counts.FreeNow, "good", "/"),
        ];
    }
}
