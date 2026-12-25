using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Calendar;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;
using OfficeBooking.Suite;

namespace OfficeBooking;

/// <summary>HTTP endpoints outside the Blazor pages: sign-out, language, iCalendar exports and data exports.</summary>
public static class Endpoints
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Map(WebApplication app)
    {
        app.MapPost("/logout", async (HttpContext context, IAntiforgery antiforgery, SuiteSettings suite, SuiteTokenStore tokens) =>
        {
            await antiforgery.ValidateRequestAsync(context);
            // A session from single sign-on also ends at the provider, which then sends the browser back here.
            var idToken = await SingleSignOn.SessionIdTokenAsync(context);
            // The session's tokens for the suite bar are discarded with it.
            tokens.Remove(context.User);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            // The sign-in page shows a notice for it, also when the provider sends the browser to the start page.
            SingleSignOn.RememberSignOut(context);
            var endSession = await SingleSignOn.EndSessionUrlAsync(context, suite, idToken);
            return endSession is null ? Results.LocalRedirect("/login") : Results.Redirect(endSession);
        });

        app.MapPost("/language", async (HttpContext context, IAntiforgery antiforgery, IDbContextFactory<BookingDbContext> dbFactory) =>
        {
            await antiforgery.ValidateRequestAsync(context);
            var form = await context.Request.ReadFormAsync();
            var language = Text.Normalize(form["language"]);
            var returnUrl = form["returnUrl"].ToString();
            context.Response.Cookies.Append(LanguageProvider.CookieName, language, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = context.Request.IsHttps,
                MaxAge = TimeSpan.FromDays(365),
            });

            if (context.User.Identity?.IsAuthenticated == true)
            {
                await using var db = await dbFactory.CreateDbContextAsync();
                var user = await db.Users.FindAsync(context.User.Id());
                if (user is not null)
                {
                    user.Locale = language;
                    await db.SaveChangesAsync();
                    // The same session in the new language: it keeps its tokens for the suite bar and the ID token
                    // stored in its properties, so that signing out still ends the session at the provider.
                    var current = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                        SuiteTokenStore.KeepSession(context.User, AccountService.Principal(user)), current.Properties);
                }
            }
            return Results.LocalRedirect(IsLocal(returnUrl) ? returnUrl : "/");
        });

        app.MapGet("/bookings/{id:int}/calendar.ics", async (int id, HttpContext context, CalendarService calendar, SettingsService settings) =>
        {
            var booking = await calendar.BookingAsync(context.User.Actor(), id);
            return booking is null
                ? Results.NotFound()
                : Ics([booking], booking.Title, settings, includeOrganizer: false, $"booking-{id}.ics");
        }).RequireAuthorization();

        app.MapGet("/export/my-bookings.ics", async (HttpContext context, IDbContextFactory<BookingDbContext> dbFactory, SettingsService settings) =>
        {
            var userId = context.User.Id();
            var bookings = await OwnBookingsAsync(dbFactory, settings, userId, includeCancelled: false);
            return Ics(bookings, Text.Get(Text.CurrentLanguage, "nav.my_bookings"), settings, includeOrganizer: false, "my-bookings.ics");
        }).RequireAuthorization();

        app.MapGet("/export/resources/{id:int}.ics", async (int id, IDbContextFactory<BookingDbContext> dbFactory, SettingsService settings) =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var resource = await db.Resources.FindAsync(id);
            if (resource is null)
            {
                return Results.NotFound();
            }
            var from = settings.Clock.UtcNow.AddDays(-30);
            var bookings = await db.Bookings.AsNoTracking().Include(b => b.Resource).Include(b => b.Organizer)
                .Where(b => b.ResourceId == id && b.Status == BookingStatus.Active && b.EndUtc > from)
                .OrderBy(b => b.StartUtc).ToListAsync();
            return Ics(bookings, resource.Name, settings, includeOrganizer: true, $"resource-{id}.ics");
        }).RequireAuthorization(policy => policy.RequireRole(nameof(UserRole.Admin)));

        // Personal calendar feed for calendar programs: the secret token in the address is the only credential,
        // so it can be turned off or replaced in My account.
        app.MapGet("/feed/{token}.ics", async (string token, IDbContextFactory<BookingDbContext> dbFactory, SettingsService settings) =>
        {
            if (token.Length < 20)
            {
                return Results.NotFound();
            }
            await using var db = await dbFactory.CreateDbContextAsync();
            var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.CalendarFeedToken == token && u.IsActive);
            if (user is null)
            {
                return Results.NotFound();
            }
            var bookings = await OwnBookingsAsync(dbFactory, settings, user.Id, includeCancelled: true);
            return Ics(bookings, Text.Get(user.Locale, "nav.my_bookings"), settings, includeOrganizer: false, "office-booking.ics");
        });

        app.MapGet("/account/data.json", async (HttpContext context, IDbContextFactory<BookingDbContext> dbFactory) =>
            await PersonalDataAsync(dbFactory, context.User.Id(), "my-data.json")).RequireAuthorization();

        app.MapGet("/admin/users/{id:int}/data.json", async (int id, IDbContextFactory<BookingDbContext> dbFactory) =>
            await PersonalDataAsync(dbFactory, id, $"user-{id}-data.json"))
            .RequireAuthorization(policy => policy.RequireRole(nameof(UserRole.Admin)));
    }

    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        // Browsers leave tabs and line breaks out of an address, so "/\t/host" would mean "//host".
        && !url.Any(char.IsControl);

    private static async Task<List<Booking>> OwnBookingsAsync(
        IDbContextFactory<BookingDbContext> dbFactory, SettingsService settings, int userId, bool includeCancelled)
    {
        var from = settings.Clock.UtcNow.AddDays(-30);
        await using var db = await dbFactory.CreateDbContextAsync();
        return await db.Bookings.AsNoTracking().Include(b => b.Resource)
            .Where(b => b.OrganizerId == userId && b.EndUtc > from && (includeCancelled || b.Status == BookingStatus.Active))
            .OrderBy(b => b.StartUtc).ToListAsync();
    }

    private static IResult Ics(IEnumerable<Booking> bookings, string name, SettingsService settings, bool includeOrganizer, string fileName)
    {
        var stamp = settings.Clock.UtcNow;
        var events = bookings.Select(b => new IcsEvent(
            b.Uid,
            b.Sequence,
            b.StartUtc,
            b.EndUtc,
            b.Title,
            string.IsNullOrWhiteSpace(b.Resource.Location) ? b.Resource.Name : $"{b.Resource.Name}, {b.Resource.Location}",
            includeOrganizer ? $"{b.Organizer.Name}{(b.Notes is null ? "" : "\n" + b.Notes)}" : b.Notes,
            !b.IsActive,
            stamp));
        var body = ICalendar.Write(events, name);
        return Results.File(System.Text.Encoding.UTF8.GetBytes(body), ICalendar.ContentType, fileName);
    }

    private static async Task<IResult> PersonalDataAsync(IDbContextFactory<BookingDbContext> dbFactory, int userId, string fileName)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var data = await PersonalData.ForUserAsync(db, userId);
        return data is null
            ? Results.NotFound()
            : Results.File(JsonSerializer.SerializeToUtf8Bytes(data, Json), "application/json", fileName);
    }
}

/// <summary>Everything the application stores about a person, for access requests.</summary>
public static class PersonalData
{
    public static async Task<object?> ForUserAsync(BookingDbContext db, int userId)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId);
        if (user is null)
        {
            return null;
        }
        var bookings = await db.Bookings.AsNoTracking().Include(b => b.Resource)
            .Where(b => b.OrganizerId == userId).OrderBy(b => b.StartUtc).ToListAsync();
        return new
        {
            exportedUtc = DateTime.UtcNow,
            account = new
            {
                user.Name,
                user.Email,
                role = user.Role.ToString(),
                language = user.Locale,
                active = user.IsActive,
                emailConfirmations = user.EmailConfirmations,
                calendarFeed = user.CalendarFeedToken is not null,
                createdUtc = user.CreatedUtc,
                lastLoginUtc = user.LastLoginUtc,
            },
            bookings = bookings.Select(b => new
            {
                resource = b.Resource.Name,
                b.Title,
                b.Notes,
                b.Attendees,
                b.IsPrivate,
                b.StartUtc,
                b.EndUtc,
                status = b.Status.ToString(),
                b.CreatedUtc,
                b.CancelledUtc,
                source = b.SourceApp is null ? null : new { app = b.SourceApp, title = b.SourceTitle, url = b.SourceUrl },
            }),
        };
    }
}
