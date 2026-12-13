using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using OfficeBooking.Suite;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

public sealed class SuiteNotificationItemsTests : IAsyncLifetime
{
    private const string PublicUrl = "https://booking.example.com";
    private TestApp app = null!;
    private User emma = null!;
    private User oliver = null!;
    private User admin = null!;
    private Resource spruce = null!;
    private Resource birch = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        emma = await app.UserAsync("Emma");
        oliver = await app.UserAsync("Oliver");
        admin = await app.UserAsync("Helen", UserRole.Admin);
        spruce = await app.ResourceAsync("Spruce");
        birch = await app.ResourceAsync("Birch");
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private DateTimeOffset Since => app.Time.Now - SuiteNotifications.DefaultRange;

    private Task<List<NotificationItem>> ItemsAsync(User user, DateTimeOffset? since = null, string language = "en") =>
        SuiteNotifications.ItemsAsync(user.Id, since ?? Since, app.Settings.Clock, app.Db, language, PublicUrl, default);

    [Fact]
    public async Task Only_the_persons_own_bookings_that_someone_else_cancelled_are_notifications()
    {
        var byAdmin = await app.Bookings.CreateAsync(As(emma), Request(birch, Monday.AddDays(2), "11:00", "12:00", "Planning"));
        var byHerself = await app.Bookings.CreateAsync(As(emma), Request(birch, Monday.AddDays(2), "13:00", "14:00", "Review"));
        var others = await app.Bookings.CreateAsync(As(oliver), Request(spruce, Monday.AddDays(2), "09:00", "10:00", "Oliver's"));
        await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(3), "09:00", "10:00", "Still on"));
        app.Time.Now = StartTime.AddMinutes(30);
        await app.Bookings.CancelAsync(As(admin), byAdmin.Id);
        await app.Bookings.CancelAsync(As(emma), byHerself.Id);
        await app.Bookings.CancelAsync(As(admin), others.Id);
        app.Time.Now = StartTime.AddHours(2);

        var item = Assert.Single(await ItemsAsync(emma));
        Assert.Equal(($"booking:{byAdmin.Id}:cancelled", SuiteNotifications.CancelledByOther, "warning"), (item.Id, item.Kind, item.Severity));
        Assert.Equal("2027-03-22T08:30:00+02:00", item.Time);
        Assert.Equal("Your booking was cancelled: Planning", item.Title);
        Assert.Equal("Birch, 24 Mar 2027 11:00 · cancelled by Helen", item.Detail);
        Assert.Equal($"{PublicUrl}/bookings/{byAdmin.Id}", item.Url);
        Assert.Matches("^[a-z0-9_.:-]{1,80}$", item.Id);
        Assert.Contains(item.Kind, SuiteNotifications.Kinds);

        var fi = Assert.Single(await ItemsAsync(emma, language: "fi"));
        Assert.Equal(("Varauksesi peruttiin: Planning", "Birch, 24.3.2027 klo 11:00 · perui Helen"), (fi.Title, fi.Detail));

        // Oliver hears of his own booking; the administrator, who did it, of nothing.
        Assert.Equal([$"booking:{others.Id}:cancelled"], (await ItemsAsync(oliver)).Select(i => i.Id));
        Assert.Empty(await ItemsAsync(admin));

        // The same notification keeps its id and time later on: a cancellation is final.
        app.Time.Now = StartTime.AddDays(3);
        Assert.Equal(item, Assert.Single(await ItemsAsync(emma)));
    }

    [Fact]
    public async Task Closing_a_resource_for_a_period_tells_the_people_whose_bookings_it_cancelled()
    {
        var booking = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(1), "09:00", "10:00", "Workshop"));
        var own = await app.Bookings.CreateAsync(As(admin), Request(spruce, Monday.AddDays(1), "10:00", "11:00", "Helen's own"));
        await app.Admin.AddPeriodAsync(As(admin), new PeriodForm
        {
            ResourceId = spruce.Id,
            StartDate = Monday.AddDays(1),
            StartMinute = 0,
            EndDate = Monday.AddDays(2),
            EndMinute = 0,
            Reason = "Painting",
            CancelBookings = true,
        });

        Assert.Equal([$"booking:{booking.Id}:cancelled"], (await ItemsAsync(emma)).Select(i => i.Id));
        Assert.DoesNotContain(await ItemsAsync(admin), i => i.Id == $"booking:{own.Id}:cancelled");
    }

    [Fact]
    public async Task Nothing_before_since_or_in_the_future()
    {
        var first = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(3), "09:00", "10:00", "First"));
        var second = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(3), "10:00", "11:00", "Second"));
        app.Time.Now = StartTime.AddHours(1);
        await app.Bookings.CancelAsync(As(admin), first.Id);
        app.Time.Now = StartTime.AddHours(3);
        await app.Bookings.CancelAsync(As(admin), second.Id);

        // Newest first.
        Assert.Equal([$"booking:{second.Id}:cancelled", $"booking:{first.Id}:cancelled"], (await ItemsAsync(emma)).Select(i => i.Id));
        // since is inclusive and leaves out what came before it.
        Assert.Equal([second.Id], (await ItemsAsync(emma, StartTime.AddHours(3))).Select(Id));
        Assert.Equal([second.Id], (await ItemsAsync(emma, StartTime.AddHours(2))).Select(Id));
        Assert.Empty(await ItemsAsync(emma, StartTime.AddHours(3).AddSeconds(1)));
        // Seen from before the second cancellation, it is in the future: not shown.
        app.Time.Now = StartTime.AddHours(2);
        Assert.Equal([first.Id], (await ItemsAsync(emma)).Select(Id));

        static int Id(NotificationItem item) => int.Parse(item.Id.Split(':')[1], CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task At_most_a_hundred_newest_first_with_short_texts()
    {
        var cancelledAt = StartTime.UtcDateTime.AddDays(-10);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            for (var i = 0; i < 105; i++)
            {
                var start = cancelledAt.AddDays(1).AddHours(i);
                db.Bookings.Add(new Booking
                {
                    ResourceId = i % 2 == 0 ? spruce.Id : birch.Id,
                    OrganizerId = emma.Id,
                    Title = i.ToString("000", CultureInfo.InvariantCulture) + new string('x', 147),
                    StartUtc = start,
                    EndUtc = start.AddMinutes(30),
                    Status = BookingStatus.Cancelled,
                    CancelledById = admin.Id,
                    CancelledUtc = cancelledAt.AddMinutes(i),
                });
            }
            await db.SaveChangesAsync();
        }

        var items = await ItemsAsync(emma);
        Assert.Equal(SuiteNotifications.MaxItems, items.Count);
        var times = items.Select(i => DateTimeOffset.Parse(i.Time, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(times.OrderDescending(), times);
        Assert.Equal(new DateTimeOffset(cancelledAt.AddMinutes(104), TimeSpan.Zero), times[0]);
        Assert.Equal(new DateTimeOffset(cancelledAt.AddMinutes(5), TimeSpan.Zero), times[^1]);
        Assert.All(items, i =>
        {
            Assert.True(i.Title.Length <= SuiteFeed.MaxTitle);
            Assert.True(i.Detail!.Length <= SuiteFeed.MaxDetail);
        });
        Assert.EndsWith("x…", items[0].Title, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2026-11-12T08:00:00Z", "2026-11-12T08:00:00+00:00")]
    [InlineData("2026-11-12t08:00:00z", "2026-11-12T08:00:00+00:00")]
    [InlineData("2026-11-12T10:00:00.123+02:00", "2026-11-12T08:00:00.123+00:00")]
    public void Since_is_an_rfc_3339_time(string since, string expected)
    {
        Assert.True(SuiteNotifications.TryGetSince(since, StartTime, out var from));
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), from);
    }

    [Theory]
    [InlineData("2026-11-12")]
    [InlineData("2026-11-12T08:00:00")]
    [InlineData("2026-11-12 08:00:00Z")]
    [InlineData("2026-13-12T08:00:00Z")]
    [InlineData("12.11.2026")]
    [InlineData("yesterday")]
    public void A_bad_since_is_refused(string since) => Assert.False(SuiteNotifications.TryGetSince(since, StartTime, out _));

    [Fact]
    public void Without_since_the_last_thirty_days_and_the_kinds_have_labels_in_both_languages()
    {
        Assert.True(SuiteNotifications.TryGetSince(null, StartTime, out var from));
        Assert.Equal(StartTime.AddDays(-30), from);
        Assert.True(SuiteNotifications.TryGetSince("", StartTime, out from));
        Assert.Equal(StartTime.AddDays(-30), from);

        var en = Assert.Single(SuiteNotifications.KindList("en"));
        var fi = Assert.Single(SuiteNotifications.KindList("fi"));
        Assert.Equal((SuiteNotifications.CancelledByOther, "Your bookings cancelled by someone else"), (en.Id, en.Label));
        Assert.Equal((SuiteNotifications.CancelledByOther, "Toisen perumat varauksesi"), (fi.Id, fi.Label));
        Assert.All(SuiteNotifications.KindList("fi").Concat(SuiteNotifications.KindList("en")), k =>
        {
            Assert.Matches("^[a-z0-9_]{1,40}$", k.Id);
            Assert.InRange(k.Label.Length, 1, 80);
        });
    }
}

public sealed class SuiteNotificationsTests(SsoOnlyFixture fixture) : IClassFixture<SsoOnlyFixture>
{
    private readonly AppFactory app = fixture.App;
    private readonly FakeOidcProvider provider = fixture.Provider;

    private async Task<HttpResponseMessage> NotificationsAsync(string? token, string query = "", string? language = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(SuiteNotifications.Path + query, UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }
        return await SingleSignOnTests.Client(app).SendAsync(request);
    }

    private string Token(string subject, string email, string role) => provider.Sign(FakeOidcProvider.Person(subject, email, role));

    private async Task<BookingDbContext> DbAsync() =>
        await app.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync();

    [Fact]
    public async Task The_notifications_require_a_valid_access_token_and_access_to_the_app()
    {
        var missing = await NotificationsAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal("no-store", missing.Headers.CacheControl!.ToString());

        var invalid = await NotificationsAsync(provider.SignWithBadSignature(FakeOidcProvider.Person("notify-admin", "admin@example.com", "admin")));
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        Assert.Contains("invalid_token", invalid.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        var noRole = await NotificationsAsync(Token("notify-none", "notify.none@example.com", "viewer"));
        Assert.Equal(HttpStatusCode.Forbidden, noRole.StatusCode);
        Assert.Equal("no-store", noRole.Headers.CacheControl!.ToString());

        // A deactivated user stays out.
        Assert.Equal(HttpStatusCode.OK, (await NotificationsAsync(Token("notify-leaver", "notify.leaver@example.com", "employee"))).StatusCode);
        await using (var db = await DbAsync())
        {
            await db.Users.Where(u => u.OidcSubject == "notify-leaver").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await NotificationsAsync(Token("notify-leaver", "notify.leaver@example.com", "employee"))).StatusCode);
    }

    [Theory]
    [InlineData("?since=2026-11-12")]
    [InlineData("?since=2026-11-12T08:00:00")]
    [InlineData("?since=not-a-time")]
    [InlineData("?since=2026-02-30T08:00:00Z")]
    public async Task A_bad_since_gives_400(string query)
    {
        var response = await NotificationsAsync(Token("notify-admin", "admin@example.com", "admin"), query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_person_hears_of_their_bookings_cancelled_by_an_administrator_in_both_languages()
    {
        // The sample employee is linked by verified email; the sample data gives everyone bookings this week.
        var token = Token("notify-employee", "employee@example.com", "employee");
        var first = await NotificationsAsync(token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("no-store", first.Headers.CacheControl!.ToString());

        var settings = app.Services.GetRequiredService<SettingsService>();
        User person;
        User admin;
        Booking own;
        await using (var db = await DbAsync())
        {
            person = await db.Users.SingleAsync(u => u.OidcSubject == "notify-employee");
            admin = await db.Users.Where(u => u.Role == UserRole.Admin && u.Id != person.Id).OrderBy(u => u.Id).FirstAsync();
            own = await db.Bookings.AsNoTracking()
                .Where(b => b.OrganizerId == person.Id && b.Status == BookingStatus.Active && b.EndUtc > settings.Clock.UtcNow)
                .OrderBy(b => b.StartUtc).FirstAsync();
        }
        var bookings = app.Services.GetRequiredService<BookingService>();
        await bookings.CancelAsync(new Actor(admin.Id, IsAdmin: true), own.Id);

        var response = await NotificationsAsync(token, "?since=" + Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-30).ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture)), "fi");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("contract").GetInt32());
        Assert.Equal("office-booking", body.GetProperty("app").GetString());
        var kind = Assert.Single(body.GetProperty("kinds").EnumerateArray());
        Assert.Equal(("booking_cancelled_by_other", "Toisen perumat varauksesi"), (kind.GetProperty("id").GetString(), kind.GetProperty("label").GetString()));
        var item = body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == $"booking:{own.Id}:cancelled");
        Assert.Equal(("booking_cancelled_by_other", "warning"), (item.GetProperty("kind").GetString(), item.GetProperty("severity").GetString()));
        Assert.Equal($"Varauksesi peruttiin: {own.Title}", item.GetProperty("title").GetString());
        Assert.EndsWith($"perui {admin.Name}", item.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal($"{FakeOidcProvider.PublicUrl}/bookings/{own.Id}", item.GetProperty("url").GetString());
        var time = DateTimeOffset.Parse(item.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
        Assert.InRange(time, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow);
        Assert.All(body.GetProperty("items").EnumerateArray(), i =>
            Assert.Contains(i.GetProperty("kind").GetString(), body.GetProperty("kinds").EnumerateArray().Select(k => k.GetProperty("id").GetString())));

        // In English, with the same id and time; nothing for the administrator who did it.
        var en = await (await NotificationsAsync(token, "", "en-GB,en;q=0.8")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Your bookings cancelled by someone else", en.GetProperty("kinds")[0].GetProperty("label").GetString());
        var again = en.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == $"booking:{own.Id}:cancelled");
        Assert.Equal($"Your booking was cancelled: {own.Title}", again.GetProperty("title").GetString());
        Assert.Equal(item.GetProperty("time").GetString(), again.GetProperty("time").GetString());
        var adminAnswer = await (await NotificationsAsync(Token("notify-admin", admin.Email, "admin"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(adminAnswer.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == $"booking:{own.Id}:cancelled");

        // A since after the cancellation leaves it out.
        var later = await (await NotificationsAsync(token, "?since=" + Uri.EscapeDataString(time.AddSeconds(1).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(later.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == $"booking:{own.Id}:cancelled");
    }
}
