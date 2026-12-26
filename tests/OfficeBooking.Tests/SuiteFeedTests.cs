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

public sealed class SuiteFeedItemsTests : IAsyncLifetime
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

    private Task<List<FeedItem>> FeedAsync(User user, DateOnly day, string language = "en", OfficeClock? clock = null) =>
        SuiteFeed.ItemsAsync(user.Id, day, clock ?? app.Settings.Clock, app.Db, language, PublicUrl, default);

    [Fact]
    public async Task The_persons_own_bookings_of_the_day_are_timed_agenda_items()
    {
        var later = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday, "14:00", "15:30", "Later today"));
        var first = await app.Bookings.CreateAsync(As(emma), Request(birch, Monday, "09:00", "10:00", "Team meeting"));
        await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(1), "09:00", "10:00", "Tomorrow"));
        await app.Bookings.CreateAsync(As(oliver), Request(spruce, Monday, "11:00", "12:00", "Someone else's"));
        var own = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday, "16:00", "17:00", "Cancelled by herself"));
        await app.Bookings.CancelAsync(As(emma), own.Id);

        var items = await FeedAsync(emma, Monday);
        Assert.Equal([$"booking:{first.Id}", $"booking:{later.Id}"], items.Select(i => i.Id));
        var item = items[0];
        Assert.Equal(("agenda", false, "neutral"), (item.Kind, item.AllDay, item.Tone));
        Assert.Equal("2027-03-22T09:00:00+02:00", item.Time);
        Assert.Equal("2027-03-22T10:00:00+02:00", item.End);
        Assert.Equal(("Team meeting", "Birch"), (item.Title, item.Detail));
        Assert.Equal($"{PublicUrl}/bookings/{first.Id}", item.Url);

        // Employees and administrators alike see only their own bookings, as on the My bookings page.
        Assert.Empty(await FeedAsync(admin, Monday));
        Assert.Equal(["Someone else's"], (await FeedAsync(oliver, Monday)).Select(i => i.Title));
        Assert.Equal(["Tomorrow"], (await FeedAsync(emma, Monday.AddDays(1))).Select(i => i.Title));
        Assert.Empty(await FeedAsync(emma, Monday.AddDays(2)));
    }

    [Fact]
    public async Task Times_are_in_the_requested_time_zone()
    {
        await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday, "09:00", "10:00", "Monday"));
        await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(7), "09:00", "10:00", "After the clock change"));

        Assert.True(SuiteFeed.TryGetDay("2027-03-22", "UTC", app.Settings.Clock, app.Time, out var utc, out var day, out _));
        Assert.Equal("2027-03-22T07:00:00+00:00", (await FeedAsync(emma, day, clock: utc)).Single().Time);
        Assert.Equal("2027-03-29T09:00:00+03:00", (await FeedAsync(emma, Monday.AddDays(7))).Single().Time);
    }

    [Fact]
    public async Task Bookings_cancelled_by_someone_else_during_the_day_are_activity()
    {
        var byAdmin = await app.Bookings.CreateAsync(As(emma), Request(birch, Monday.AddDays(2), "11:00", "12:00", "Planning"));
        var byHerself = await app.Bookings.CreateAsync(As(emma), Request(birch, Monday.AddDays(2), "13:00", "14:00", "Review"));
        app.Time.Now = StartTime.AddMinutes(30);
        await app.Bookings.CancelAsync(As(admin), byAdmin.Id);
        await app.Bookings.CancelAsync(As(emma), byHerself.Id);
        app.Time.Now = StartTime.AddHours(2);

        var item = (await FeedAsync(emma, Monday)).Single();
        Assert.Equal(($"booking:{byAdmin.Id}:cancelled", "activity", "warning", false), (item.Id, item.Kind, item.Tone, item.AllDay));
        Assert.True(item.Mine);
        Assert.Equal("2027-03-22T08:30:00+02:00", item.Time);
        Assert.Null(item.End);
        Assert.Equal("Booking cancelled: Planning", item.Title);
        Assert.Equal("Birch, 24 Mar 2027 11:00 · cancelled by Helen", item.Detail);
        Assert.Equal($"{PublicUrl}/bookings/{byAdmin.Id}", item.Url);
        var fi = (await FeedAsync(emma, Monday, "fi")).Single();
        Assert.Equal(("Varaus peruttu: Planning", "Birch, 24.3.2027 klo 11:00 · perui Helen"), (fi.Title, fi.Detail));

        // Not on other days, and not before it happened.
        Assert.Empty(await FeedAsync(emma, Monday.AddDays(1)));
        app.Time.Now = StartTime.AddMinutes(15);
        Assert.Empty(await FeedAsync(emma, Monday));
        // The administrator's own feed does not show what the administrator did to others' bookings.
        app.Time.Now = StartTime.AddHours(2);
        Assert.Empty(await FeedAsync(admin, Monday));
    }

    [Fact]
    public async Task At_most_fifty_items_sorted_by_time_with_short_texts()
    {
        app.Time.Now = StartTime.AddHours(-1);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var start = new DateTime(2027, 3, 22, 5, 0, 0, DateTimeKind.Utc);
            for (var i = 0; i < 55; i++)
            {
                db.Bookings.Add(new Booking
                {
                    ResourceId = i % 2 == 0 ? spruce.Id : birch.Id,
                    OrganizerId = emma.Id,
                    Title = i.ToString("00", CultureInfo.InvariantCulture) + new string('x', 148),
                    StartUtc = start.AddMinutes(10 * (54 - i)),
                    EndUtc = start.AddMinutes((10 * (54 - i)) + 10),
                });
            }
            await db.SaveChangesAsync();
        }

        var items = await FeedAsync(emma, Monday);
        Assert.Equal(SuiteFeed.MaxItems, items.Count);
        Assert.Equal(items.OrderBy(i => DateTimeOffset.Parse(i.Time, CultureInfo.InvariantCulture)), items);
        Assert.Equal("2027-03-22T07:00:00+02:00", items[0].Time);
        Assert.All(items, i =>
        {
            Assert.True(i.Title.Length <= SuiteFeed.MaxTitle);
            Assert.Matches("^[a-z0-9_.:-]{1,80}$", i.Id);
        });

        // A booking title has at most 150 characters, but a cancellation's title adds to it.
        var cut = SuiteFeed.Limit("Booking cancelled: " + new string('x', 150), SuiteFeed.MaxTitle);
        Assert.Equal(SuiteFeed.MaxTitle, cut.Length);
        Assert.EndsWith("x…", cut, StringComparison.Ordinal);
    }

    [Fact]
    public void The_day_defaults_to_today_in_the_organisation_time_zone_and_bad_values_are_refused()
    {
        // 23:30 UTC on Sunday is already Monday in Helsinki, the organisation's time zone.
        app.Time.Now = new DateTimeOffset(2027, 3, 21, 23, 30, 0, TimeSpan.Zero);
        Assert.True(SuiteFeed.TryGetDay(null, null, app.Settings.Clock, app.Time, out var clock, out var day, out _));
        Assert.Equal((Monday, "Europe/Helsinki"), (day, clock.Zone.Id));
        Assert.True(SuiteFeed.TryGetDay(null, "UTC", app.Settings.Clock, app.Time, out clock, out day, out _));
        Assert.Equal(Monday.AddDays(-1), day);
        Assert.True(SuiteFeed.TryGetDay("2027-02-28", "America/New_York", app.Settings.Clock, app.Time, out clock, out day, out _));
        Assert.Equal((new DateOnly(2027, 2, 28), "America/New_York"), (day, clock.Zone.Id));

        foreach (var (date, tz) in new[] { ("2027-02-30", "UTC"), ("22.3.2027", "UTC"), ("2027-3-22", "UTC"), ("2027-03-22", "Mars/Olympus"), ("2027-03-22", "../etc/passwd") })
        {
            Assert.False(SuiteFeed.TryGetDay(date, tz, app.Settings.Clock, app.Time, out _, out _, out var problem));
            Assert.NotEmpty(problem);
        }
    }
}

public sealed class SuiteFeedTests(SsoOnlyFixture fixture) : IClassFixture<SsoOnlyFixture>
{
    private readonly AppFactory app = fixture.App;
    private readonly FakeOidcProvider provider = fixture.Provider;

    private async Task<HttpResponseMessage> FeedAsync(string? token, string query = "", string? language = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(SuiteFeed.Path + query, UriKind.Relative));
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
    public async Task The_feed_requires_a_valid_access_token_and_access_to_the_app()
    {
        var missing = await FeedAsync(null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal("no-store", missing.Headers.CacheControl!.ToString());

        var invalid = await FeedAsync(provider.SignWithBadSignature(FakeOidcProvider.Person("feed-admin", "admin@example.com", "admin")));
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        Assert.Contains("invalid_token", invalid.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await FeedAsync(Token("feed-none", "feed.none@example.com", "viewer"))).StatusCode);

        // A deactivated user stays out.
        Assert.Equal(HttpStatusCode.OK, (await FeedAsync(Token("feed-leaver", "feed.leaver@example.com", "employee"))).StatusCode);
        await using (var db = await DbAsync())
        {
            await db.Users.Where(u => u.OidcSubject == "feed-leaver").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await FeedAsync(Token("feed-leaver", "feed.leaver@example.com", "employee"))).StatusCode);
    }

    [Theory]
    [InlineData("?date=2027-13-01")]
    [InlineData("?date=22.3.2027")]
    [InlineData("?date=2027-03-22&tz=Europe/Nowhere")]
    [InlineData("?tz=FLE%20Standard%20Time")]
    public async Task A_bad_date_or_time_zone_gives_400(string query)
    {
        var response = await FeedAsync(Token("feed-admin", "admin@example.com", "admin"), query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_feed_shows_the_persons_bookings_and_cancellations_in_both_languages()
    {
        // The sample employee is linked by verified email; the sample data gives everyone bookings this week.
        var token = Token("feed-employee", "oliver@example.com", "employee");
        Assert.Equal(HttpStatusCode.OK, (await FeedAsync(token)).StatusCode);
        var settings = app.Services.GetRequiredService<SettingsService>();
        var clock = settings.Clock;
        List<Booking> bookings;
        User oliver;
        User admin;
        await using (var db = await DbAsync())
        {
            oliver = await db.Users.SingleAsync(u => u.OidcSubject == "feed-employee");
            admin = await db.Users.Where(u => u.Role == UserRole.Admin && u.Id != oliver.Id).OrderBy(u => u.Id).FirstAsync();
            bookings = await db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Active).ToListAsync();
        }
        var own = bookings.Where(b => b.OrganizerId == oliver.Id && b.EndUtc > clock.UtcNow).OrderBy(b => b.StartUtc).First();
        var day = clock.LocalDate(own.StartUtc);
        var (start, end) = clock.DayRange(day);
        var expected = bookings.Where(b => b.OrganizerId == oliver.Id && b.StartUtc < end && b.EndUtc > start && b.EndUtc > clock.UtcNow).Select(b => $"booking:{b.Id}").ToHashSet();
        var others = bookings.Where(b => b.OrganizerId != oliver.Id).Select(b => $"booking:{b.Id}").ToHashSet();
        Assert.NotEmpty(others);

        var response = await FeedAsync(token, $"?date={day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&tz=Europe/Helsinki", "fi");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("contract").GetInt32());
        Assert.Equal("office-booking", body.GetProperty("app").GetString());
        Assert.Equal(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), body.GetProperty("date").GetString());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(expected, items.Select(i => i.GetProperty("id").GetString()!).ToHashSet());
        Assert.DoesNotContain(items, i => others.Contains(i.GetProperty("id").GetString()!));
        var item = items.Single(i => i.GetProperty("id").GetString() == $"booking:{own.Id}");
        Assert.Equal(SuiteFeed.Rfc3339(own.StartUtc, clock.Zone), item.GetProperty("time").GetString());
        Assert.Equal(SuiteFeed.Rfc3339(own.EndUtc, clock.Zone), item.GetProperty("end").GetString());
        Assert.False(item.GetProperty("allDay").GetBoolean());
        Assert.All(items, i => Assert.True(i.GetProperty("mine").GetBoolean()));
        Assert.Equal(own.Title, item.GetProperty("title").GetString());
        Assert.Equal($"{FakeOidcProvider.PublicUrl}/bookings/{own.Id}", item.GetProperty("url").GetString());
        var times = items.Select(i => DateTimeOffset.Parse(i.GetProperty("time").GetString()!, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(times.Order(), times);

        // An administrator cancels one of the person's bookings: today's feed shows it, in either language.
        await app.Services.GetRequiredService<BookingService>().CancelAsync(new Actor(admin.Id, IsAdmin: true), own.Id);
        var en = await (await FeedAsync(token, "?tz=Europe/Helsinki", "en-GB,en;q=0.8")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(clock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), en.GetProperty("date").GetString());
        var cancelled = en.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == $"booking:{own.Id}:cancelled");
        Assert.Equal("activity", cancelled.GetProperty("kind").GetString());
        Assert.Equal($"Booking cancelled: {own.Title}", cancelled.GetProperty("title").GetString());
        Assert.EndsWith($"cancelled by {admin.Name}", cancelled.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.True(DateTimeOffset.Parse(cancelled.GetProperty("time").GetString()!, CultureInfo.InvariantCulture) <= DateTimeOffset.UtcNow);
        var fi = await (await FeedAsync(token, "", "fi")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(fi.GetProperty("items").EnumerateArray(), i => i.GetProperty("title").GetString() == $"Varaus peruttu: {own.Title}");

        // The administrator's own feed has none of the person's bookings.
        var adminFeed = await (await FeedAsync(Token("feed-admin", admin.Email, "admin"), $"?date={day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(adminFeed.GetProperty("items").EnumerateArray(), i => expected.Contains(i.GetProperty("id").GetString()!));
    }
}
