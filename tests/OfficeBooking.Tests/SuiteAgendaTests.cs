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

public sealed class SuiteAgendaItemsTests : IAsyncLifetime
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

    private Task<List<FeedItem>> AgendaAsync(User user, DateOnly first, DateOnly last, OfficeClock? clock = null, bool all = false) =>
        SuiteAgenda.ItemsAsync(user.Id, first, last, clock ?? app.Settings.Clock, app.Db, PublicUrl, all, default);

    [Theory]
    [InlineData(UserRole.Employee)]
    [InlineData(UserRole.Admin)]
    public async Task The_numbers_and_My_bookings_equal_the_items_of_Today_for_every_role(UserRole role)
    {
        var person = await app.UserAsync("Paula", role);
        var ended = await app.Bookings.CreateAsync(As(person), Request(spruce, Monday, "08:30", "09:00", "Ended by then"));
        var ongoing = await app.Bookings.CreateAsync(As(person), Request(spruce, Monday, "09:00", "10:00", "Ongoing"));
        var later = await app.Bookings.CreateAsync(As(person), Request(spruce, Monday, "14:00", "15:00", "Later today"));
        var cancelled = await app.Bookings.CreateAsync(As(person), Request(birch, Monday, "16:00", "17:00", "Cancelled"));
        await app.Bookings.CancelAsync(As(person), cancelled.Id);
        var wednesday = await app.Bookings.CreateAsync(As(person), Request(spruce, Monday.AddDays(2), "09:00", "10:00", "Wednesday"));
        // Another person's private booking, which the calendar shows only as reserved, is in nobody else's Today.
        var secret = await app.Bookings.CreateAsync(As(oliver), Request(birch, Monday, "11:00", "12:00", "Salary discussion") with { IsPrivate = true });
        app.Time.Now = StartTime.AddMinutes(75);

        await AgreeAsync(person, [ongoing.Id, later.Id], [ongoing.Id, later.Id, wednesday.Id]);
        await AgreeAsync(oliver, [secret.Id], [secret.Id]);
        await AgreeAsync(emma, [], []);

        // Without the scope, as a calendar subscription asks, the ended booking stays in the calendar.
        Assert.Equal([$"booking:{ended.Id}", $"booking:{ongoing.Id}", $"booking:{later.Id}"], (await AgendaAsync(person, Monday, Monday)).Select(i => i.Id));

        // On Tuesday nothing of Monday is open any more: a booking that is over does not wait for anybody.
        app.Time.Now = StartTime.AddDays(1);
        await AgreeAsync(person, [], [wednesday.Id]);
    }

    private async Task AgreeAsync(User user, int[] today, int[] week)
    {
        var day = app.Settings.Clock.Today;
        var counts = await SuiteSummary.CountAsync(user.Id, app.Db, app.Settings, app.Calendar, default);
        // The dashboard's Today asks from 84 days back to 7 days ahead.
        var items = await AgendaAsync(user, day.AddDays(-84), day.AddDays(7), all: true);
        Assert.Equal(week.Select(id => $"booking:{id}"), items.Select(i => i.Id));
        Assert.All(items, i => Assert.Equal(("neutral", true), (i.Tone, i.Mine)));
        Assert.Equal((await app.Calendar.MyBookingsAsync(As(user), upcoming: true)).Select(b => $"booking:{b.Id}"), items.Select(i => i.Id));
        Assert.Equal((today.Length, week.Length), (counts.BookingsToday, counts.Upcoming7Days));
        Assert.Equal(counts.BookingsToday, (await AgendaAsync(user, day, day, all: true)).Count);

        var feed = await SuiteFeed.ItemsAsync(user.Id, day, app.Settings.Clock, app.Db, "en", PublicUrl, default);
        Assert.Equal(today.Select(id => $"booking:{id}"), feed.Where(i => i.Kind == "agenda").Select(i => i.Id));
        Assert.All(feed, i => Assert.True(i.Mine));
    }

    [Fact]
    public async Task The_agenda_has_the_persons_bookings_of_the_range_with_the_ids_of_the_feed()
    {
        var later = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday, "14:00", "15:30", "Later today"));
        var first = await app.Bookings.CreateAsync(As(emma), Request(birch, Monday, "09:00", "10:00", "Team meeting"));
        var friday = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(4), "09:00", "10:00", "Friday"));
        var outside = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(10), "09:00", "10:00", "Too late"));
        var oliversOwn = await app.Bookings.CreateAsync(As(oliver), Request(birch, Monday.AddDays(1), "11:00", "12:00", "Someone else's"));
        var cancelled = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday.AddDays(2), "16:00", "17:00", "Cancelled"));
        await app.Bookings.CancelAsync(As(admin), cancelled.Id);
        // A weekly series is stored as one booking per occurrence; the clocks go forward on Sunday 28 March.
        var weekly = await app.Bookings.CreateSeriesAsync(As(emma), Request(birch, Monday.AddDays(1), "08:00", "08:30", "Stand-up"),
            new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekdaySet.Tuesday, Monday.AddDays(22)), skipUnavailable: false);

        var items = await AgendaAsync(emma, Monday, Monday.AddDays(8));
        Assert.Equal(
            [$"booking:{first.Id}", $"booking:{later.Id}", $"booking:{weekly[0].Id}", $"booking:{friday.Id}", $"booking:{weekly[1].Id}"],
            items.Select(i => i.Id));
        Assert.All(items, i => Assert.Equal(("agenda", false, "neutral"), (i.Kind, i.AllDay, i.Tone)));
        Assert.Equal(("2027-03-30T08:00:00+03:00", "2027-03-30T08:30:00+03:00"), (items[^1].Time, items[^1].End));
        Assert.Equal(("Team meeting", "Birch", $"{PublicUrl}/bookings/{first.Id}"), (items[0].Title, items[0].Detail, items[0].Url));
        Assert.DoesNotContain(items, i => i.Id == $"booking:{outside.Id}" || i.Id == $"booking:{oliversOwn.Id}" || i.Id == $"booking:{cancelled.Id}");
        Assert.Equal(items.OrderBy(i => DateTimeOffset.Parse(i.Time, CultureInfo.InvariantCulture)), items);

        // Every day's feed agenda is part of the agenda, with the same items.
        for (var day = Monday; day <= Monday.AddDays(8); day = day.AddDays(1))
        {
            var feed = await SuiteFeed.ItemsAsync(emma.Id, day, app.Settings.Clock, app.Db, "en", PublicUrl, default);
            Assert.All(feed.Where(i => i.Kind == "agenda"), i => Assert.Contains(i, items));
        }
        var monday = await SuiteFeed.ItemsAsync(emma.Id, Monday, app.Settings.Clock, app.Db, "en", PublicUrl, default);
        Assert.Equal((await AgendaAsync(emma, Monday, Monday)).Select(i => i.Id), monday.Where(i => i.Kind == "agenda").Select(i => i.Id));

        // Employees and administrators alike get only their own bookings.
        Assert.Equal([$"booking:{oliversOwn.Id}"], (await AgendaAsync(oliver, Monday, Monday.AddDays(8))).Select(i => i.Id));
        Assert.Empty(await AgendaAsync(admin, Monday, Monday.AddDays(8)));
        Assert.Equal([$"booking:{friday.Id}"], (await AgendaAsync(emma, Monday.AddDays(3), Monday.AddDays(4))).Select(i => i.Id));
    }

    [Fact]
    public async Task The_days_are_those_of_the_requested_time_zone()
    {
        // 00:30 on Tuesday in Helsinki is still Monday in UTC.
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var start = new DateTime(2027, 3, 22, 22, 30, 0, DateTimeKind.Utc);
            db.Bookings.Add(new Booking { ResourceId = spruce.Id, OrganizerId = emma.Id, Title = "Night", StartUtc = start, EndUtc = start.AddHours(1) });
            await db.SaveChangesAsync();
        }
        Assert.True(SuiteAgenda.TryGetRange("2027-03-22", "2027-03-22", "UTC", app.Settings.Clock, app.Time, out var utc, out var first, out var last, out _));
        Assert.Equal("2027-03-22T22:30:00+00:00", (await AgendaAsync(emma, first, last, utc)).Single().Time);
        Assert.Empty(await AgendaAsync(emma, Monday, Monday));
        Assert.Equal("2027-03-23T00:30:00+02:00", (await AgendaAsync(emma, Monday.AddDays(1), Monday.AddDays(1))).Single().Time);
    }

    [Fact]
    public async Task At_most_five_hundred_items_sorted_by_time()
    {
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var start = new DateTime(2027, 3, 22, 5, 0, 0, DateTimeKind.Utc);
            for (var i = 0; i < 510; i++)
            {
                var at = start.AddDays(i % 60).AddMinutes(10 * (i / 60));
                db.Bookings.Add(new Booking
                {
                    ResourceId = i % 2 == 0 ? spruce.Id : birch.Id,
                    OrganizerId = emma.Id,
                    Title = "Booking " + i.ToString(CultureInfo.InvariantCulture),
                    StartUtc = at,
                    EndUtc = at.AddMinutes(5),
                });
            }
            await db.SaveChangesAsync();
        }

        var items = await AgendaAsync(emma, Monday, Monday.AddDays(SuiteAgenda.MaxDays - 1));
        Assert.Equal(SuiteAgenda.MaxItems, items.Count);
        Assert.Equal(items.OrderBy(i => DateTimeOffset.Parse(i.Time, CultureInfo.InvariantCulture)).ThenBy(i => i.Id, StringComparer.Ordinal), items);
        Assert.Equal(items.Count, items.Select(i => i.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("2027-03-22", null, null)]
    [InlineData(null, "2027-03-22", null)]
    [InlineData("2027-03-22", "2027-03-21", null)]
    [InlineData("2027-02-30", "2027-03-01", null)]
    [InlineData("22.3.2027", "2027-03-29", null)]
    [InlineData("2027-03-22", "2027-3-29", null)]
    [InlineData("2027-01-01", "2027-04-03", null)]
    [InlineData("2027-03-22", "2027-03-29", "Mars/Olympus")]
    [InlineData("2027-03-22", "2027-03-29", "FLE Standard Time")]
    public void A_missing_or_bad_range_or_time_zone_is_refused(string? from, string? to, string? tz)
    {
        Assert.False(SuiteAgenda.TryGetRange(from, to, tz, app.Settings.Clock, app.Time, out _, out _, out _, out var problem));
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void A_range_of_one_to_ninety_two_days_is_accepted()
    {
        Assert.True(SuiteAgenda.TryGetRange("2027-01-01", "2027-04-02", null, app.Settings.Clock, app.Time, out var clock, out var first, out var last, out _));
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 4, 2), "Europe/Helsinki"), (first, last, clock.Zone.Id));
        Assert.True(SuiteAgenda.TryGetRange("2027-03-22", "2027-03-22", "America/New_York", app.Settings.Clock, app.Time, out clock, out _, out _, out _));
        Assert.Equal("America/New_York", clock.Zone.Id);
    }
}

public sealed class SuiteAgendaTests(SsoOnlyFixture fixture) : IClassFixture<SsoOnlyFixture>
{
    private readonly AppFactory app = fixture.App;
    private readonly FakeOidcProvider provider = fixture.Provider;

    private async Task<HttpResponseMessage> GetAsync(string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await SingleSignOnTests.Client(app).SendAsync(request);
    }

    private string Token(string subject, string email, string role) => provider.Sign(FakeOidcProvider.Person(subject, email, role));

    [Fact]
    public async Task The_agenda_requires_a_valid_access_token_and_access_to_the_app()
    {
        const string Query = "?from=2027-03-22&to=2027-03-28";
        var missing = await GetAsync(SuiteAgenda.Path + Query, null);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal("no-store", missing.Headers.CacheControl!.ToString());
        var invalid = await GetAsync(SuiteAgenda.Path + Query, provider.SignWithBadSignature(FakeOidcProvider.Person("agenda-admin", "admin@example.com", "admin")));
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(SuiteAgenda.Path + Query, Token("agenda-none", "agenda.none@example.com", "viewer"))).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?from=2027-03-22")]
    [InlineData("?to=2027-03-22")]
    [InlineData("?from=2027-03-22&to=2027-03-21")]
    [InlineData("?from=2027-01-01&to=2027-04-03")]
    [InlineData("?from=2027-13-01&to=2027-13-02")]
    [InlineData("?from=2027-03-22&to=2027-03-28&tz=Europe/Nowhere")]
    public async Task A_bad_range_or_time_zone_gives_400(string query)
    {
        var response = await GetAsync(SuiteAgenda.Path + query, Token("agenda-employee", "agenda.employee@example.com", "employee"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task The_agenda_lists_the_persons_bookings_with_the_ids_of_the_feed()
    {
        // The sample employee is linked by verified email; the sample data gives everyone bookings this week and next.
        var token = Token("agenda-oliver", "oliver@example.com", "employee");
        var settings = app.Services.GetRequiredService<SettingsService>();
        var clock = settings.Clock;
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(SuiteFeed.Path, token)).StatusCode);
        List<Booking> bookings;
        int oliverId;
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync())
        {
            oliverId = (await db.Users.SingleAsync(u => u.OidcSubject == "agenda-oliver")).Id;
            bookings = await db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Active).ToListAsync();
        }
        var from = Recurrence.StartOfWeek(clock.Today);
        var to = from.AddDays(13);
        var (start, end) = (clock.DayRange(from).Start, clock.DayRange(to).End);
        var expected = bookings.Where(b => b.OrganizerId == oliverId && b.StartUtc < end && b.EndUtc > start).OrderBy(b => b.StartUtc).ToList();
        Assert.NotEmpty(expected);

        var text = (DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var response = await GetAsync($"{SuiteAgenda.Path}?from={text(from)}&to={text(to)}&tz=Europe/Helsinki", token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((1, "office-booking", text(from), text(to)), (body.GetProperty("contract").GetInt32(), body.GetProperty("app").GetString(),
            body.GetProperty("from").GetString(), body.GetProperty("to").GetString()));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(expected.Select(b => $"booking:{b.Id}"), items.Select(i => i.GetProperty("id").GetString()));
        Assert.All(items, i => Assert.Equal("agenda", i.GetProperty("kind").GetString()));

        // The feed of a day with bookings has the same items.
        var day = clock.LocalDate(expected.First(b => b.EndUtc > clock.UtcNow.AddMinutes(1)).StartUtc);
        var feed = await (await GetAsync($"{SuiteFeed.Path}?date={text(day)}&tz=Europe/Helsinki", token)).Content.ReadFromJsonAsync<JsonElement>();
        var agendaById = items.ToDictionary(i => i.GetProperty("id").GetString()!, i => i.GetRawText());
        var feedAgenda = feed.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("kind").GetString() == "agenda").ToList();
        Assert.NotEmpty(feedAgenda);
        Assert.All(feedAgenda, i => Assert.Equal(agendaById[i.GetProperty("id").GetString()!], i.GetRawText()));

        // With scope=all what the My bookings page lists, each marked as the person's own; an unknown scope is ignored.
        var range = $"{SuiteAgenda.Path}?from={text(from)}&to={text(to)}&tz=Europe/Helsinki";
        var before = clock.UtcNow;
        var all = await (await GetAsync(range + "&scope=all", token)).Content.ReadFromJsonAsync<JsonElement>();
        var after = clock.UtcNow;
        var upcoming = all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToHashSet();
        Assert.Subset(expected.Where(b => b.EndUtc > before).Select(b => $"booking:{b.Id}").ToHashSet(), upcoming);
        Assert.Superset(expected.Where(b => b.EndUtc > after).Select(b => $"booking:{b.Id}").ToHashSet(), upcoming);
        Assert.All(all.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("mine").GetBoolean()));
        var unknown = await (await GetAsync(range + "&scope=team", token)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(body.GetProperty("items").GetRawText(), unknown.GetProperty("items").GetRawText());

        // A range of 92 days is allowed; an administrator gets only their own bookings.
        var admin = await (await GetAsync($"{SuiteAgenda.Path}?from={text(from)}&to={text(from.AddDays(91))}", Token("agenda-admin", "agenda.admin@example.com", "admin")))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(admin.GetProperty("items").EnumerateArray());
    }
}
