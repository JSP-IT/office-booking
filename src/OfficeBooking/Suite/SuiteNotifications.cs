using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Suite;

/// <summary>A kind of notification that the app can send to the person, with its translated name.</summary>
public sealed record NotificationKind(string Id, string Label);

/// <summary>One notification for the bell and the notification panel of the JSP-IT Business Suite dashboard.</summary>
public sealed record NotificationItem(
    string Id,
    string Kind,
    string Severity,
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail,
    string Time,
    string Url);

/// <summary>The answer of <c>GET /api/suite/notifications</c> (integration contract 1).</summary>
public sealed record NotificationsResponse(int Contract, string App, IReadOnlyList<NotificationKind> Kinds, IReadOnlyList<NotificationItem> Items);

/// <summary>
/// What the person should know, from the data the app already has: their bookings that someone else, such as an
/// administrator closing a room, cancelled, so they can book another time or place. The dashboard keeps the read and
/// dismissed marks; the app only answers what is true now.
/// </summary>
public static partial class SuiteNotifications
{
    public const string Path = "/api/suite/notifications";
    public const int MaxItems = 100;

    public const string CancelledByOther = "booking_cancelled_by_other";

    /// <summary>Every kind. Employees and administrators alike can receive each of them for their own bookings.</summary>
    public static readonly IReadOnlyList<string> Kinds = [CancelledByOther];

    /// <summary>Without <c>since</c> the notifications of the last 30 days.</summary>
    public static readonly TimeSpan DefaultRange = TimeSpan.FromDays(30);

    /// <summary>The answer to a <c>since</c> parameter that is not an RFC 3339 time.</summary>
    public const string SinceProblem = "since must be an RFC 3339 date and time with an offset, such as 2026-11-12T08:00:00Z.";

    public static void MapSuiteNotifications(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, IConfiguration configuration, string? since, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }

            var clock = settings.Clock;
            var now = new DateTimeOffset(clock.UtcNow);
            if (!TryGetSince(since, now, out var from))
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: SinceProblem);
            }

            var items = await ItemsAsync(user.Id, from, clock, dbFactory, language, suite.PublicUrl, ct);
            return Results.Json(new NotificationsResponse(1, SuiteSummary.App, KindList(language), items));
        }).AllowAnonymous();

    /// <summary>The kinds with their labels in the language.</summary>
    public static List<NotificationKind> KindList(string language) =>
        [.. Kinds.Select(k => new NotificationKind(k, Text.Get(language, "suite.kind." + k)))];

    /// <summary>Reads <c>since</c>: an RFC 3339 date and time with <c>Z</c> or an offset. Without it, 30 days before now.</summary>
    public static bool TryGetSince(string? since, DateTimeOffset now, out DateTimeOffset from)
    {
        from = now - DefaultRange;
        if (string.IsNullOrEmpty(since))
        {
            return true;
        }
        if (since.Length > 40 || !Rfc3339().IsMatch(since)
            || !DateTimeOffset.TryParse(since.ToUpperInvariant(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }
        from = parsed;
        return true;
    }

    /// <summary>
    /// The person's notifications whose time is from <paramref name="since"/> up to now, newest first, at most
    /// <see cref="MaxItems"/>: each booking of the person that someone else cancelled (an administrator on the booking's
    /// page, or by closing the resource for a period), at the time it was cancelled. A cancellation is final, so the
    /// notification and its time never change. What the person did themselves is never a notification.
    /// </summary>
    public static async Task<List<NotificationItem>> ItemsAsync(int userId, DateTimeOffset since, OfficeClock clock,
        IDbContextFactory<BookingDbContext> dbFactory, string language, string publicUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(dbFactory);
        var from = since.UtcDateTime;
        var now = clock.UtcNow;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var cancelled = await db.Bookings.AsNoTracking().Include(b => b.Resource).Include(b => b.CancelledBy)
            .Where(b => b.OrganizerId == userId && b.Status == BookingStatus.Cancelled && b.CancelledById != userId
                && b.CancelledUtc >= from && b.CancelledUtc <= now)
            .OrderByDescending(b => b.CancelledUtc).ThenByDescending(b => b.Id)
            .Take(MaxItems)
            .ToListAsync(ct);

        return [.. cancelled.Select(b => new NotificationItem(
            $"booking:{b.Id.ToString(CultureInfo.InvariantCulture)}:cancelled",
            CancelledByOther,
            "warning",
            SuiteFeed.Limit(Text.Format(language, "suite.notify.cancelled", b.Title), SuiteFeed.MaxTitle),
            SuiteFeed.Limit(SuiteFeed.CancelledDetail(b, clock, language), SuiteFeed.MaxDetail),
            SuiteFeed.Rfc3339(b.CancelledUtc!.Value, clock.Zone),
            SuiteFeed.BookingUrl(publicUrl, b)))];
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d{1,9})?([Zz]|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Rfc3339();
}
