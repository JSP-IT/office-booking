using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using OfficeBooking.Suite;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

/// <summary>The times of the booking endpoints, on the application's services (Helsinki, see <see cref="TestApp"/>).</summary>
public sealed class SuiteBookingTimeTests : IAsyncLifetime
{
    private TestApp app = null!;

    public async ValueTask InitializeAsync() => app = await CreateAsync();

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private SuiteBookings.TimeOfRequest Read(string? start, string? end, string? date = null) =>
        SuiteBookings.ReadTime(start, end, date, app.Settings.Current);

    [Fact]
    public void Start_and_end_become_a_local_day_and_minutes()
    {
        var time = Read("2027-03-23T10:00:00+02:00", "2027-03-23T11:30:00+02:00");
        Assert.Equal(((SuiteBookings.Slot?)new SuiteBookings.Slot(Monday.AddDays(1), 600, 690), BookingProblem.None, (string?)null), (time.Slot, time.Problem, time.Invalid));

        // Any offset names the same instant; the end may be the following midnight.
        Assert.Equal(new SuiteBookings.Slot(Monday.AddDays(1), 600, 690), Read("2027-03-23T08:00:00Z", "2027-03-23T09:30:00.000Z").Slot);
        Assert.Equal(new SuiteBookings.Slot(Monday, 1380, 1440), Read("2027-03-22T23:00:00+02:00", "2027-03-23T00:00:00+02:00").Slot);
    }

    [Fact]
    public void A_date_means_its_opening_hours_and_a_closed_day_has_no_time()
    {
        Assert.Equal(new SuiteBookings.Slot(Monday, 7 * 60, 18 * 60), Read(null, null, "2027-03-22").Slot);
        var sunday = Read(null, null, "2027-03-28");
        Assert.Equal(((SuiteBookings.Slot?)null, BookingProblem.Closed, (string?)null), (sunday.Slot, sunday.Problem, sunday.Invalid));
    }

    [Fact]
    public void Times_off_the_steps_or_in_a_repeated_hour_cannot_be_booked()
    {
        Assert.Equal(BookingProblem.NotOnGrid, Read("2027-03-23T10:00:30+02:00", "2027-03-23T11:00:00+02:00").Problem);
        Assert.Equal(BookingProblem.NotOnGrid, Read("2027-03-23T10:00:00.5+02:00", "2027-03-23T11:00:00+02:00").Problem);
        // The 15-minute steps themselves are checked with the other rules of the resource.
        Assert.Equal(BookingProblem.None, Read("2027-03-23T10:10:00+02:00", "2027-03-23T11:00:00+02:00").Problem);

        // 03:30 occurs twice in Helsinki on 31 October 2027; local times mean the first one (+03:00).
        Assert.Equal(BookingProblem.None, Read("2027-10-31T03:30:00+03:00", "2027-10-31T04:00:00+02:00").Problem);
        Assert.Equal(BookingProblem.NonexistentTime, Read("2027-10-31T03:30:00+02:00", "2027-10-31T05:00:00+02:00").Problem);
    }

    [Theory]
    [InlineData("2027-03-23T10:00:00+02:00", null, null)]
    [InlineData("2027-03-23T10:00:00+02:00", "2027-03-23T10:00:00+02:00", null)]
    [InlineData("2027-03-23T11:00:00+02:00", "2027-03-23T10:00:00+02:00", null)]
    [InlineData("2027-03-23T22:00:00+02:00", "2027-03-24T01:00:00+02:00", null)]
    [InlineData("2027-03-23T10:00:00", "2027-03-23T11:00:00", null)]
    [InlineData("2027-03-23 10:00:00+02:00", "2027-03-23 11:00:00+02:00", null)]
    [InlineData("2027-03-23T10:00:00+02:00\n", "2027-03-23T11:00:00+02:00", null)]
    [InlineData("23.3.2027 10:00", "23.3.2027 11:00", null)]
    [InlineData("2027-03-23T10:00:00+02:00", "2027-03-23T11:00:00+02:00", "2027-03-23")]
    [InlineData(null, null, "2027-02-30")]
    [InlineData(null, null, "23.3.2027")]
    [InlineData(null, null, null)]
    public void Other_values_are_not_valid(string? start, string? end, string? date) =>
        Assert.NotNull(Read(start, end, date).Invalid);

    [Fact]
    public void Reasons_are_the_contracts_codes()
    {
        foreach (var problem in Enum.GetValues<BookingProblem>())
        {
            Assert.Matches("^[a-z_]+$", SuiteBookings.Reason(problem));
        }
        Assert.Equal(("booked", "unavailable", "outside_opening_hours"),
            (SuiteBookings.Reason(BookingProblem.Overlap), SuiteBookings.Reason(BookingProblem.ResourceInactive), SuiteBookings.Reason(BookingProblem.OutsideOpeningHours)));
    }
}

/// <summary>The booking endpoints, on the running application with single sign-on (SQLite, real time).</summary>
public sealed class SuiteBookingsTests(SsoOnlyFixture fixture) : IClassFixture<SsoOnlyFixture>
{
    private readonly AppFactory app = fixture.App;
    private readonly FakeOidcProvider provider = fixture.Provider;

    private string Token(string subject, string role = "employee") => provider.Sign(FakeOidcProvider.Person(subject, subject + "@example.com", role));

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body = null, string? key = null,
        string? ifMatch = null, string? language = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = new StringContent(body as string ?? JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        }
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }
        if (language is not null)
        {
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
        }
        return await SingleSignOnTests.Client(app).SendAsync(request);
    }

    private SettingsService Settings => app.Services.GetRequiredService<SettingsService>();

    /// <summary>An open day a few days ahead.</summary>
    private DateOnly Day() => DayFrom(Settings.Clock.Today.AddDays(3), open: true);

    /// <summary>The first day from the given one that is open, or closed.</summary>
    private DateOnly DayFrom(DateOnly day, bool open)
    {
        for (var i = 0; i < 7; i++, day = day.AddDays(1))
        {
            if (Settings.Current.HoursOn(day).IsOpen == open)
            {
                return day;
            }
        }
        throw new InvalidOperationException("The test needs both open and closed weekdays.");
    }

    private string At(DateOnly day, string time) => SuiteFeed.Rfc3339(Settings.Clock.ToUtc(day, Minute(time))!.Value, Settings.Clock.Zone);

    private async Task<Resource> RoomAsync(int capacity = 6, ResourceType type = ResourceType.MeetingRoom)
    {
        var resource = new Resource { Name = "Room " + Guid.NewGuid().ToString("N")[..8], Type = type, Capacity = capacity, Location = "2nd floor" };
        await using var db = await app.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync();
        db.Resources.Add(resource);
        await db.SaveChangesAsync();
        return resource;
    }

    private object Body(Resource resource, DateOnly day, string start, string end, string title = "Weekly meeting") => new
    {
        resource = resource.Id.ToString(CultureInfo.InvariantCulture),
        start = At(day, start),
        end = At(day, end),
        title,
        attendees = 4,
        source = new { app = "meeting-minutes", title = "Weekly meeting 15.12.2026", url = "https://meetings.example.com/meetings/12" },
    };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error, string? reason = null)
    {
        Assert.Equal(status, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(error, body.GetProperty("error").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        if (reason is not null)
        {
            Assert.Equal(reason, body.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task The_endpoints_require_a_valid_access_token_and_are_off_without_single_sign_on()
    {
        var paths = new[] { (HttpMethod.Get, SuiteBookings.Path + "/availability?date=2027-03-22"), (HttpMethod.Post, SuiteBookings.Path),
            (HttpMethod.Get, SuiteBookings.Path + "/1"), (HttpMethod.Put, SuiteBookings.Path + "/1"), (HttpMethod.Delete, SuiteBookings.Path + "/1") };
        foreach (var (method, path) in paths)
        {
            var missing = await SendAsync(method, path, null, method == HttpMethod.Get ? null : "{}");
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
            Assert.Equal("no-store", missing.Headers.CacheControl!.ToString());
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, path, Token("bk-viewer", "viewer"), method == HttpMethod.Get ? null : "{}")).StatusCode);
        }

        await using var plain = new AppFactory();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(SuiteBookings.Path + "/availability?date=2027-03-22", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token("bk-employee"));
        Assert.Equal(HttpStatusCode.NotFound, (await SingleSignOnTests.Client(plain).SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Availability_lists_the_resources_with_why_they_cannot_be_booked()
    {
        var day = Day();
        var free = await RoomAsync(capacity: 10);
        var small = await RoomAsync(capacity: 2);
        var taken = await RoomAsync(capacity: 10);
        var desk = await RoomAsync(capacity: 1, ResourceType.Workstation);
        var booked = await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-other"), Body(taken, day, "09:30", "11:30"));
        Assert.Equal(HttpStatusCode.Created, booked.StatusCode);

        var query = $"/availability?start={Uri.EscapeDataString(At(day, "10:00"))}&end={Uri.EscapeDataString(At(day, "11:00"))}&type=room&attendees=4";
        var response = await SendAsync(HttpMethod.Get, SuiteBookings.Path + query, Token("bk-emma"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var body = await JsonAsync(response);
        Assert.Equal((1, "office-booking"), (body.GetProperty("contract").GetInt32(), body.GetProperty("app").GetString()));
        Assert.Equal((At(day, "10:00"), At(day, "11:00")), (body.GetProperty("start").GetString(), body.GetProperty("end").GetString()));
        var resources = body.GetProperty("resources").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetString()!);
        Assert.All(resources.Values, r => Assert.Equal("room", r.GetProperty("type").GetString()));
        Assert.DoesNotContain(desk.Id.ToString(CultureInfo.InvariantCulture), resources.Keys);

        var room = resources[free.Id.ToString(CultureInfo.InvariantCulture)];
        Assert.Equal((free.Name, "2nd floor", 10, true), (room.GetProperty("name").GetString(), room.GetProperty("location").GetString(),
            room.GetProperty("capacity").GetInt32(), room.GetProperty("available").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, room.GetProperty("reason").ValueKind);
        var busy = resources[taken.Id.ToString(CultureInfo.InvariantCulture)];
        Assert.Equal((false, "booked"), (busy.GetProperty("available").GetBoolean(), busy.GetProperty("reason").GetString()));
        Assert.Equal("Already booked at 09:30–11:30.", busy.GetProperty("message").GetString());
        Assert.Equal("over_capacity", resources[small.Id.ToString(CultureInfo.InvariantCulture)].GetProperty("reason").GetString());

        // The opening hours of a day, in Finnish; a closed day has no time.
        var fi = await JsonAsync(await SendAsync(HttpMethod.Get, SuiteBookings.Path + $"/availability?date={day:yyyy-MM-dd}&type=desk", Token("bk-emma"), language: "fi"));
        var hours = Settings.Current.HoursOn(day);
        Assert.Equal(At(day, BookingService.FormatMinute(hours.OpensMinute)), fi.GetProperty("start").GetString());
        Assert.Contains(fi.GetProperty("resources").EnumerateArray(), r => r.GetProperty("id").GetString() == desk.Id.ToString(CultureInfo.InvariantCulture)
            && r.GetProperty("type").GetString() == "desk");
        var closedDay = DayFrom(day, open: false);
        var closed = await JsonAsync(await SendAsync(HttpMethod.Get, SuiteBookings.Path + $"/availability?date={closedDay:yyyy-MM-dd}", Token("bk-emma"), language: "fi"));
        Assert.Equal(JsonValueKind.Null, closed.GetProperty("start").ValueKind);
        Assert.All(closed.GetProperty("resources").EnumerateArray(), r =>
        {
            Assert.Equal("closed", r.GetProperty("reason").GetString());
            Assert.Equal("Toimisto on suljettu tänä päivänä.", r.GetProperty("message").GetString());
        });

        // An offset given with a plain "+" (a space once decoded) is understood too.
        var plus = await SendAsync(HttpMethod.Get, SuiteBookings.Path + $"/availability?start={At(day, "10:00")}&end={At(day, "11:00")}", Token("bk-emma"));
        Assert.Equal(HttpStatusCode.OK, plus.StatusCode);

        foreach (var bad in new[] { "/availability", "/availability?date=2027-02-30", "/availability?date=2027-03-22&type=sauna", "/availability?date=2027-03-22&attendees=0" })
        {
            await AssertErrorAsync(await SendAsync(HttpMethod.Get, SuiteBookings.Path + bad, Token("bk-emma")), HttpStatusCode.BadRequest, "validation");
        }
    }

    [Fact]
    public async Task A_booking_is_the_persons_own_and_a_repeated_key_returns_it()
    {
        var day = Day();
        var room = await RoomAsync();
        const string Key = "meeting-minutes:meeting:12:booking:1";
        var body = Body(room, day, "10:00", "11:00");

        var created = await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-emma"), body, Key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("\"1\"", created.Headers.ETag!.ToString());
        var booking = (await JsonAsync(created)).GetProperty("booking");
        var id = booking.GetProperty("id").GetString()!;
        Assert.Equal($"{SuiteBookings.Path}/{id}", created.Headers.Location!.ToString());
        Assert.Equal((1, "active", "Weekly meeting", At(day, "10:00"), At(day, "11:00")), (booking.GetProperty("version").GetInt32(),
            booking.GetProperty("status").GetString(), booking.GetProperty("title").GetString(), booking.GetProperty("start").GetString(),
            booking.GetProperty("end").GetString()));
        Assert.Equal($$"""{"id":"{{room.Id}}","name":"{{room.Name}}","type":"room","location":"2nd floor"}""", booking.GetProperty("resource").GetRawText());
        Assert.Equal($"{FakeOidcProvider.PublicUrl}/bookings/{id}", booking.GetProperty("url").GetString());

        // Saved as the person's own booking, with where it came from.
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync())
        {
            var saved = await db.Bookings.Include(b => b.Organizer).SingleAsync(b => b.Id == int.Parse(id, CultureInfo.InvariantCulture));
            Assert.Equal(("bk-emma@example.com", 4, "meeting-minutes", "https://meetings.example.com/meetings/12"),
                (saved.Organizer.Email, saved.Attendees, saved.SourceApp, saved.SourceUrl));
        }

        // The same key and body: the same booking, without booking again.
        var replay = await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-emma"), body, Key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(id, (await JsonAsync(replay)).GetProperty("booking").GetProperty("id").GetString());

        // The same key with another body, and another person with the same key.
        await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-emma"), Body(room, day, "12:00", "13:00"), Key),
            HttpStatusCode.UnprocessableEntity, "idempotency_key_reused");
        await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-oliver"), body, Key), HttpStatusCode.Conflict, "not_bookable", "booked");
        var other = await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-oliver"), Body(room, day, "12:00", "13:00"), Key);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);

        // Someone else's booking is not found; an administrator sees it, as on the booking's page.
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"{SuiteBookings.Path}/{id}", Token("bk-oliver")), HttpStatusCode.NotFound, "not_found");
        await AssertErrorAsync(await SendAsync(HttpMethod.Delete, $"{SuiteBookings.Path}/{id}", Token("bk-oliver")), HttpStatusCode.NotFound, "not_found");
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"{SuiteBookings.Path}/999999", Token("bk-emma")), HttpStatusCode.NotFound, "not_found");
        await AssertErrorAsync(await SendAsync(HttpMethod.Get, $"{SuiteBookings.Path}/abc", Token("bk-emma")), HttpStatusCode.NotFound, "not_found");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"{SuiteBookings.Path}/{id}", Token("bk-boss", "admin"))).StatusCode);
        var own = await SendAsync(HttpMethod.Get, $"{SuiteBookings.Path}/{id}", Token("bk-emma"));
        Assert.Equal((HttpStatusCode.OK, "\"1\""), (own.StatusCode, own.Headers.ETag!.ToString()));
    }

    [Fact]
    public async Task The_apps_own_rules_apply()
    {
        var day = Day();
        var room = await RoomAsync(capacity: 3);
        var hours = Settings.Current.HoursOn(day);
        async Task Refused(object body, string reason) =>
            await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"), body), HttpStatusCode.Conflict, "not_bookable", reason);

        await Refused(Body(room, day, BookingService.FormatMinute(hours.ClosesMinute - 30), BookingService.FormatMinute(hours.ClosesMinute + 30)), "outside_opening_hours");
        await Refused(Body(room, day, "10:10", "11:00"), "not_on_grid");
        await Refused(new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), end = At(day, "11:00"), title = "Big", attendees = 9 }, "over_capacity");
        await Refused(Body(room, DayFrom(Settings.Clock.Today.AddDays(-14), open: true), "10:00", "11:00"), "in_past");
        await Refused(Body(room, DayFrom(Settings.Clock.Today.AddDays(Settings.Current.Settings.MaxDaysAhead + 1), open: true), "10:00", "11:00"), "too_far_ahead");
        var closedDay = DayFrom(day, open: false);
        await Refused(new { resource = room.Id.ToString(CultureInfo.InvariantCulture), date = closedDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), title = "Closed" }, "closed");

        // A whole working day with date.
        var whole = await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"),
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), title = "First day" });
        Assert.Equal(HttpStatusCode.Created, whole.StatusCode);
        var booking = (await JsonAsync(whole)).GetProperty("booking");
        Assert.Equal((At(day, BookingService.FormatMinute(hours.OpensMinute)), At(day, BookingService.FormatMinute(hours.ClosesMinute))),
            (booking.GetProperty("start").GetString(), booking.GetProperty("end").GetString()));

        // Finnish messages.
        var fi = await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"),
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), end = At(day, "11:00"), title = "Overlap" }, language: "fi");
        Assert.StartsWith("Aika on jo varattu", (await JsonAsync(fi)).GetProperty("message").GetString(), StringComparison.Ordinal);

        // Requests that are not valid.
        await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"), "{"), HttpStatusCode.BadRequest, "invalid_json");
        foreach (var bad in new object[]
        {
            "[]",
            new { resource = room.Id, start = At(day, "10:00"), end = At(day, "11:00"), title = "Number id" },
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), end = At(day, "11:00"), title = " " },
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), end = At(day, "11:00"), title = new string('x', 151) },
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), end = At(day, "11:00"), title = "T", attendees = "4" },
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), end = At(day, "11:00"), title = "T", source = new { app = "meeting-minutes", url = "javascript:alert(1)" } },
            new { resource = room.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "10:00"), title = "No end" },
        })
        {
            await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"), bad), HttpStatusCode.BadRequest, "validation");
        }
        await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"), Body(room, day, "10:00", "11:00"), "bad key"),
            HttpStatusCode.BadRequest, "validation");
        await AssertErrorAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-rules"),
            new { resource = "999999", start = At(day, "10:00"), end = At(day, "11:00"), title = "Unknown" }), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task A_booking_is_changed_and_cancelled_with_its_version()
    {
        var day = Day();
        var room = await RoomAsync();
        var other = await RoomAsync();
        var created = await JsonAsync(await SendAsync(HttpMethod.Post, SuiteBookings.Path, Token("bk-sync"), Body(room, day, "10:00", "11:00")));
        var path = $"{SuiteBookings.Path}/{created.GetProperty("booking").GetProperty("id").GetString()}";

        // A new time and room; a missing source keeps the stored one.
        var moved = await SendAsync(HttpMethod.Put, path, Token("bk-sync"),
            new { resource = other.Id.ToString(CultureInfo.InvariantCulture), start = At(day, "13:00"), end = At(day, "14:30"), title = "Moved meeting" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("\"2\"", moved.Headers.ETag!.ToString());
        var booking = (await JsonAsync(moved)).GetProperty("booking");
        Assert.Equal((2, "Moved meeting", At(day, "13:00"), other.Id.ToString(CultureInfo.InvariantCulture)), (booking.GetProperty("version").GetInt32(),
            booking.GetProperty("title").GetString(), booking.GetProperty("start").GetString(), booking.GetProperty("resource").GetProperty("id").GetString()));
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync())
        {
            var saved = await db.Bookings.SingleAsync(b => b.Id == int.Parse(booking.GetProperty("id").GetString()!, CultureInfo.InvariantCulture));
            Assert.Equal(("meeting-minutes", "https://meetings.example.com/meetings/12"), (saved.SourceApp, saved.SourceUrl));
        }

        // A stale version, a change that breaks a rule and another person's change are refused.
        await AssertErrorAsync(await SendAsync(HttpMethod.Put, path, Token("bk-sync"), Body(room, day, "10:00", "11:00"), ifMatch: "\"1\""),
            HttpStatusCode.PreconditionFailed, "version_mismatch");
        await AssertErrorAsync(await SendAsync(HttpMethod.Put, path, Token("bk-sync"), Body(room, day, "10:00", "11:00"), ifMatch: "one"), HttpStatusCode.BadRequest, "validation");
        await AssertErrorAsync(await SendAsync(HttpMethod.Put, path, Token("bk-sync"), Body(room, day, "10:00", "10:20")), HttpStatusCode.Conflict, "not_bookable", "not_on_grid");
        await AssertErrorAsync(await SendAsync(HttpMethod.Put, path, Token("bk-stranger"), Body(room, day, "10:00", "11:00")), HttpStatusCode.NotFound, "not_found");
        await AssertErrorAsync(await SendAsync(HttpMethod.Delete, path, Token("bk-sync"), ifMatch: "\"1\""), HttpStatusCode.PreconditionFailed, "version_mismatch");

        // Cancelling, twice, gives the same answer; a cancelled booking cannot be changed.
        var cancelled = await SendAsync(HttpMethod.Delete, path, Token("bk-sync"), ifMatch: "W/\"2\"");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var first = (await JsonAsync(cancelled)).GetProperty("booking");
        Assert.Equal(("cancelled", 3), (first.GetProperty("status").GetString(), first.GetProperty("version").GetInt32()));
        var again = await SendAsync(HttpMethod.Delete, path, Token("bk-sync"));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(first.GetRawText(), (await JsonAsync(again)).GetProperty("booking").GetRawText());
        await AssertErrorAsync(await SendAsync(HttpMethod.Put, path, Token("bk-sync"), Body(room, day, "10:00", "11:00")), HttpStatusCode.Conflict, "not_bookable", "cancelled");

        // The room is free again for others.
        var free = await JsonAsync(await SendAsync(HttpMethod.Get,
            SuiteBookings.Path + $"/availability?start={Uri.EscapeDataString(At(day, "13:00"))}&end={Uri.EscapeDataString(At(day, "14:00"))}", Token("bk-stranger")));
        Assert.True(free.GetProperty("resources").EnumerateArray().Single(r => r.GetProperty("id").GetString() == other.Id.ToString(CultureInfo.InvariantCulture))
            .GetProperty("available").GetBoolean());
    }
}
