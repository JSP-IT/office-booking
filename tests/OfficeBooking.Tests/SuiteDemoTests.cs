using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Email;
using OfficeBooking.Scheduling;
using OfficeBooking.Suite;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

public sealed class DemoDataTests : IAsyncLifetime
{
    private const string PublicUrl = "https://booking.example.com";
    private TestApp app = null!;
    private User helen = null!;

    public async ValueTask InitializeAsync()
    {
        app = await CreateAsync();
        helen = await app.UserAsync("Helen", UserRole.Admin);
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    private Task<(int Items, List<int> Resources)> AddAsync(string language = "en", OfficeClock? clock = null) =>
        DemoData.ReplaceAsync(app.Db, helen.Id, clock ?? app.Settings.Clock, language, default);

    private async Task<int> CountAsync()
    {
        await using var db = await app.Db.CreateDbContextAsync();
        return await DemoData.CountAsync(db, default);
    }

    [Fact]
    public async Task Adding_creates_marked_demo_data_with_bookings_for_the_caller_today()
    {
        var (items, resources) = await AddAsync();

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.Equal((6, 12, 6, 1, 38, 1), (
                await db.Users.CountAsync(u => u.IsDemo), await db.Resources.CountAsync(r => r.IsDemo), await db.Equipment.CountAsync(e => e.IsDemo),
                await db.BookingSeries.CountAsync(s => s.IsDemo), await db.Bookings.CountAsync(b => b.IsDemo), await db.UnavailablePeriods.CountAsync(p => p.IsDemo)));
            Assert.Equal(64, items);
            Assert.Equal(12, resources.Distinct().Count());
            // Everything but the caller is demo data; the caller is not changed.
            Assert.False(await db.Bookings.AnyAsync(b => !b.IsDemo));
            var caller = await db.Users.SingleAsync(u => !u.IsDemo);
            Assert.Equal((helen.Id, "Helen", UserRole.Admin, true), (caller.Id, caller.Name, caller.Role, caller.IsActive));

            // Fictitious people who cannot sign in.
            var people = await db.Users.Where(u => u.IsDemo).OrderBy(u => u.Id).ToListAsync();
            Assert.Equal("Maija Virtanen", people[0].Name);
            Assert.Contains(people, u => u.Email == "anna.makinen@demo.invalid");
            Assert.All(people, u =>
            {
                Assert.EndsWith("@demo.invalid", u.Email, StringComparison.Ordinal);
                Assert.Equal((false, false, false, null), (u.IsActive, u.HasPassword, u.EmailConfirmations, u.OidcSubject));
            });

            // The caller's share: today, in the next days, in the past, a weekly meeting and one cancelled earlier today.
            var clock = app.Settings.Clock;
            var now = clock.UtcNow;
            var (start, end) = clock.DayRange(Monday);
            var own = await db.Bookings.Where(b => b.OrganizerId == helen.Id).ToListAsync();
            Assert.Equal(17, own.Count);
            Assert.Contains(own, b => b.IsActive && b.StartUtc >= start && b.StartUtc < end && b.EndUtc > now);
            Assert.Contains(own, b => b.IsActive && b.EndUtc < now);
            Assert.Contains(own, b => b.IsActive && b.StartUtc > now.AddDays(14));
            Assert.Equal(8, own.Count(b => b.SeriesId is not null));
            var cancelled = own.Single(b => !b.IsActive);
            Assert.True(cancelled.CancelledUtc >= start && cancelled.CancelledUtc <= now);
            Assert.True(cancelled.CreatedUtc < cancelled.CancelledUtc);
            Assert.All(await db.Bookings.ToListAsync(), b => Assert.True(b.CreatedUtc <= now));
            // Colleagues have bookings too, also today.
            Assert.Contains(await db.Bookings.Where(b => b.OrganizerId != helen.Id).ToListAsync(), b => b.StartUtc >= start && b.StartUtc < end);
        }

        // The suite summary and today's feed have something for the caller, including an activity item.
        var counts = await SuiteSummary.CountAsync(helen.Id, app.Db, app.Settings, app.Calendar, default);
        Assert.True(counts is { BookingsToday: > 0, Upcoming7Days: > 0, FreeNow: > 0 }, counts.ToString());
        var feed = await SuiteFeed.ItemsAsync(helen.Id, Monday, app.Settings.Clock, app.Db, "en", PublicUrl, default);
        Assert.Contains(feed, i => i.Kind == "agenda" && i.Title == "Weekly team meeting");
        Assert.Contains(feed, i => i.Kind == "agenda" && i.Title == "Quotation meeting with a customer");
        var activity = Assert.Single(feed, i => i.Kind == "activity");
        Assert.Equal(("Booking cancelled: Product demo for a customer", "warning"), (activity.Title, activity.Tone));
        Assert.EndsWith("cancelled by Maija Virtanen", activity.Detail, StringComparison.Ordinal);
        Assert.True(DateTimeOffset.Parse(activity.Time, CultureInfo.InvariantCulture) <= app.Time.Now);
    }

    [Fact]
    public async Task Adding_again_replaces_the_set_in_the_new_language()
    {
        var first = await AddAsync("en");
        var second = await AddAsync("fi");
        Assert.Equal(first.Items, second.Items);
        Assert.Equal(first.Items, await CountAsync());

        await using var db = await app.Db.CreateDbContextAsync();
        Assert.Equal(38, await db.Bookings.CountAsync());
        Assert.Equal(6, await db.Users.CountAsync(u => u.IsDemo));
        Assert.Equal(8, await db.Bookings.CountAsync(b => b.Title == "Viikkopalaveri"));
        Assert.False(await db.Bookings.AnyAsync(b => b.Title == "Weekly team meeting"));
        Assert.True(await db.Resources.AnyAsync(r => r.Name == "Neuvotteluhuone Päijänne"));
        Assert.Equal("fi", (await db.Users.FirstAsync(u => u.IsDemo)).Locale);
        var feed = await SuiteFeed.ItemsAsync(helen.Id, Monday, app.Settings.Clock, app.Db, "fi", PublicUrl, default);
        Assert.Contains(feed, i => i.Title == "Varaus peruttu: Tuote-esittely asiakkaalle");
    }

    [Fact]
    public async Task Removing_deletes_only_demo_rows_and_keeps_real_records_that_refer_to_them()
    {
        var emma = await app.UserAsync("Emma");
        var spruce = await app.ResourceAsync("Spruce");
        var realBooking = await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday, "10:00", "11:00", "Real meeting"));
        await AddAsync();

        // Real records that refer to demo records, as people could make them while the demo data is there.
        int onDemoRoom, cancelledByDemo, organizedForDemo, inDemoSeries;
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var saimaa = await db.Resources.SingleAsync(r => r.Name == "Meeting room Saimaa");
            var projector = await db.Resources.SingleAsync(r => r.Name == "Portable projector");
            var maija = await db.Users.SingleAsync(u => u.Email == "maija.virtanen@demo.invalid");
            var juha = await db.Users.SingleAsync(u => u.Email == "juha.nieminen@demo.invalid");
            var series = await db.BookingSeries.SingleAsync();
            var video = await db.Equipment.SingleAsync(e => e.Name == "Video conferencing");
            (await db.Resources.Include(r => r.Equipment).SingleAsync(r => r.Id == spruce.Id)).Equipment.Add(video);

            Booking Real(int resourceId, int organizerId, int day, string title)
            {
                var start = new DateTime(2027, 6, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);
                var booking = new Booking { ResourceId = resourceId, OrganizerId = organizerId, Title = title, StartUtc = start, EndUtc = start.AddHours(1) };
                db.Bookings.Add(booking);
                return booking;
            }
            var a = Real(saimaa.Id, emma.Id, 0, "Emma in a demo room");
            var b = Real(spruce.Id, emma.Id, 1, "Cancelled by a demo administrator");
            b.Status = BookingStatus.Cancelled;
            b.CancelledById = maija.Id;
            b.CancelledUtc = app.Time.Now.UtcDateTime.AddDays(-3);
            var c = Real(spruce.Id, juha.Id, 2, "Booked for a demo user");
            var d = Real(spruce.Id, emma.Id, 3, "In a demo series");
            d.SeriesId = series.Id;
            db.UnavailablePeriods.Add(new UnavailablePeriod { ResourceId = projector.Id, StartUtc = a.StartUtc, EndUtc = a.EndUtc, Reason = "Lent out" });
            await db.SaveChangesAsync();
            (onDemoRoom, cancelledByDemo, organizedForDemo, inDemoSeries) = (a.Id, b.Id, c.Id, d.Id);
        }

        var (items, _) = await DemoData.ClearAsync(app.Db, default);
        Assert.Equal(0, items);
        Assert.Equal(0, await CountAsync());

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            // The real bookings are all there; nullable references to demo rows are cleared.
            var bookings = await db.Bookings.OrderBy(b => b.Id).ToListAsync();
            Assert.Equal([realBooking.Id, onDemoRoom, cancelledByDemo, organizedForDemo, inDemoSeries], bookings.Select(b => b.Id));
            Assert.Null(bookings.Single(b => b.Id == cancelledByDemo).CancelledById);
            Assert.Null(bookings.Single(b => b.Id == inDemoSeries).SeriesId);
            Assert.Empty(await db.BookingSeries.ToListAsync());

            // A demo room with a real booking, a demo resource with a real unavailable period and a demo user with a real
            // booking stay as ordinary records; the rest of the demo data is gone.
            Assert.Equal(["Meeting room Saimaa", "Portable projector", "Spruce"], await db.Resources.OrderBy(r => r.Name).Select(r => r.Name).ToListAsync());
            Assert.Equal(["Emma", "Helen", "Juha Nieminen"], await db.Users.OrderBy(u => u.Name).Select(u => u.Name).ToListAsync());
            Assert.Single(await db.UnavailablePeriods.ToListAsync());

            // The real resource lost only the link to the deleted demo equipment.
            Assert.Empty((await db.Resources.Include(r => r.Equipment).SingleAsync(r => r.Id == spruce.Id)).Equipment);
            Assert.Empty(await db.Equipment.ToListAsync());
        }

        // The app works as before: the person's day, the summary, and new demo data next to the kept records.
        Assert.Equal(["Real meeting"], (await SuiteFeed.ItemsAsync(emma.Id, Monday, app.Settings.Clock, app.Db, "en", PublicUrl, default)).Select(i => i.Title));
        Assert.Empty(await SuiteFeed.ItemsAsync(helen.Id, Monday, app.Settings.Clock, app.Db, "en", PublicUrl, default));
        await app.Bookings.CreateAsync(As(emma), Request(spruce, Monday, "13:00", "14:00", "After the demo"));
        await AddAsync();
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.True(await db.Resources.AnyAsync(r => r.Name == "Meeting room Saimaa (example)" && r.IsDemo));
            Assert.True(await db.Users.AnyAsync(u => u.Email == "juha.nieminen2@demo.invalid" && u.IsDemo));
            Assert.False(await db.Resources.AnyAsync(r => r.Name == "Meeting room Saimaa" && r.IsDemo));
        }
        await DemoData.ClearAsync(app.Db, default);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.Equal(6, await db.Bookings.CountAsync());
            Assert.Equal(3, await db.Resources.CountAsync());
        }
    }

    [Fact]
    public async Task Real_names_are_kept_and_existing_equipment_is_used()
    {
        await app.ResourceAsync("Meeting room Saimaa");
        await app.Admin.AddEquipmentAsync("Whiteboard");
        await AddAsync();

        await using var db = await app.Db.CreateDbContextAsync();
        var real = await db.Resources.SingleAsync(r => r.Name == "Meeting room Saimaa");
        Assert.False(real.IsDemo);
        var demo = await db.Resources.Include(r => r.Equipment).SingleAsync(r => r.Name == "Meeting room Saimaa (example)");
        Assert.True(demo.IsDemo);
        var whiteboard = Assert.Single(demo.Equipment, e => e.Name == "Whiteboard");
        Assert.False(whiteboard.IsDemo);
        Assert.Equal(5, await db.Equipment.CountAsync(e => e.IsDemo));

        await DemoData.ClearAsync(app.Db, default);
        Assert.Equal(["Whiteboard"], await db.Equipment.Select(e => e.Name).ToListAsync());
        Assert.Equal(["Meeting room Saimaa"], await db.Resources.Select(r => r.Name).ToListAsync());
    }

    [Fact]
    public async Task Demo_users_cannot_sign_in_or_be_linked_by_single_sign_on()
    {
        await AddAsync();
        Assert.Equal(LoginOutcome.Invalid, (await app.Accounts.LoginAsync("maija.virtanen@demo.invalid", "demo-password")).Outcome);

        // Not even when an administrator has activated the user and the provider says the address is verified.
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Users.Where(u => u.IsDemo).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, true));
        }
        var link = await app.Accounts.LinkSingleSignOnAsync("sub-maija", "Maija.Virtanen@demo.invalid", emailVerified: true, "Maija Virtanen",
            UserRole.Admin, "fi", signIn: true);
        Assert.Equal((SsoLinkOutcome.DemoUser, null), (link.Outcome, link.User));
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            Assert.False(await db.Users.AnyAsync(u => u.OidcSubject != null));
        }
    }

    [Fact]
    public async Task Demo_data_never_sends_email()
    {
        var notifier = new EmailNotifier(Options.Create(new EmailOptions { Host = "smtp.example.com", From = "booking@example.com" }),
            app.Db, app.Settings, new NoTransport(), NullLogger<EmailNotifier>.Instance);
        var spruce = await app.ResourceAsync("Spruce");
        var real = await app.Bookings.CreateAsync(As(helen), Request(spruce, Monday, "10:00", "11:00", "Real meeting"));
        await AddAsync();
        int demoBooking, forDemoUser;
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            // Even when an administrator has activated a demo user who wants confirmations.
            await db.Users.Where(u => u.IsDemo).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, true).SetProperty(u => u.EmailConfirmations, true));
            demoBooking = (await db.Bookings.FirstAsync(b => b.IsDemo && b.OrganizerId == helen.Id && b.Status == BookingStatus.Active && b.EndUtc > app.Time.Now.UtcDateTime)).Id;
            var juha = await db.Users.SingleAsync(u => u.Email == "juha.nieminen@demo.invalid");
            forDemoUser = (await app.Bookings.CreateAsync(As(helen), Request(spruce, Monday, "13:00", "14:00", "For Juha") with { OrganizerId = juha.Id })).Id;
        }

        // The caller's real booking is confirmed by email; a demo booking, also one of the caller's, and a demo user are not.
        var message = await notifier.BuildAsync(BookingChange.Created, [real.Id], default);
        Assert.Equal("helen@example.com", Assert.IsType<MailboxAddress>(Assert.Single(message!.To)).Address);
        await app.Bookings.CancelAsync(As(helen), demoBooking);
        Assert.Null(await notifier.BuildAsync(BookingChange.Cancelled, [demoBooking], default));
        Assert.Null(await notifier.BuildAsync(BookingChange.Created, [forDemoUser], default));
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var demoUsersBooking = await db.Bookings.FirstAsync(b => b.IsDemo && b.Organizer.IsDemo);
            Assert.Null(await notifier.BuildAsync(BookingChange.Updated, [demoUsersBooking.Id], default));
        }
    }

    [Theory]
    [InlineData(null, "fi", "Tilavaraus")]
    [InlineData("", "en", "Office Booking")]
    [InlineData("Front desk", "fi", "Front desk")]
    public async Task An_email_comes_from_the_app_by_its_name_in_the_persons_language(string? fromName, string language, string expected)
    {
        var notifier = new EmailNotifier(Options.Create(new EmailOptions { Host = "smtp.example.com", From = "booking@example.com", FromName = fromName }),
            app.Db, app.Settings, new NoTransport(), NullLogger<EmailNotifier>.Instance);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Users.Where(u => u.Id == helen.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, language));
        }
        var booking = await app.Bookings.CreateAsync(As(helen), Request(await app.ResourceAsync("Spruce"), Monday, "10:00", "11:00", "Meeting"));

        var message = await notifier.BuildAsync(BookingChange.Created, [booking.Id], default);

        Assert.Equal(expected, Assert.Single(message!.From).Name);
        Assert.Contains(SuiteApps.Name("office-booking", language), message.TextBody, StringComparison.Ordinal);
    }

    private sealed class NoTransport : IEmailTransport
    {
        public Task SendAsync(MimeMessage message, CancellationToken ct) => throw new InvalidOperationException("Nothing is sent in this test.");
    }

    [Fact]
    public async Task Days_are_relative_to_today_in_the_requested_time_zone()
    {
        // 23:40 UTC on Monday is 01:40 on Tuesday in Helsinki and 19:40 on Monday in New York (UTC-4).
        app.Time.Now = new DateTimeOffset(2027, 3, 22, 23, 40, 0, TimeSpan.Zero);
        Assert.True(SuiteFeed.TryGetDay(null, "America/New_York", app.Settings.Clock, app.Time, out var newYork, out var day, out _));
        Assert.Equal(Monday, day);
        await AddAsync(clock: newYork);

        var feed = await SuiteFeed.ItemsAsync(helen.Id, Monday, newYork, app.Db, "en", PublicUrl, default);
        var meeting = Assert.Single(feed, i => i.Title == "Quotation meeting with a customer");
        Assert.Equal(("2027-03-22T20:30:00-04:00", "2027-03-22T21:30:00-04:00"), (meeting.Time, meeting.End));
        var activity = Assert.Single(feed, i => i.Kind == "activity");
        Assert.Equal("2027-03-22T17:40:00-04:00", activity.Time);

        // Late in the evening the meeting is under way and ends at midnight; the cancellation is still earlier today.
        app.Time.Now = new DateTimeOffset(2027, 3, 23, 3, 50, 0, TimeSpan.Zero);
        await AddAsync(clock: newYork);
        feed = await SuiteFeed.ItemsAsync(helen.Id, Monday, newYork, app.Db, "en", PublicUrl, default);
        meeting = Assert.Single(feed, i => i.Title == "Quotation meeting with a customer");
        Assert.Equal(("2027-03-22T23:00:00-04:00", "2027-03-23T00:00:00-04:00"), (meeting.Time, meeting.End));
        Assert.Equal("2027-03-22T21:50:00-04:00", Assert.Single(feed, i => i.Kind == "activity").Time);
        Assert.True((await SuiteSummary.CountAsync(helen.Id, app.Db, app.Settings, app.Calendar, default)).Upcoming7Days > 0);
    }
}

public sealed class SuiteDemoTests(SsoOnlyFixture fixture) : IClassFixture<SsoOnlyFixture>
{
    private readonly AppFactory app = fixture.App;
    private readonly FakeOidcProvider provider = fixture.Provider;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, string? language = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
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

    private static async Task<(bool Present, int Items)> DemoAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("contract").GetInt32());
        Assert.Equal("office-booking", body.GetProperty("app").GetString());
        var demo = body.GetProperty("demo");
        return (demo.GetProperty("present").GetBoolean(), demo.GetProperty("items").GetInt32());
    }

    [Fact]
    public async Task Only_administrators_can_add_or_remove_the_demo_data()
    {
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Delete })
        {
            var missing = await SendAsync(method, SuiteDemo.Path, null);
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
            Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
            Assert.Equal("no-store", missing.Headers.CacheControl!.ToString());
            var invalid = await SendAsync(method, SuiteDemo.Path, provider.SignWithBadSignature(FakeOidcProvider.Person("demo-admin", "demo.admin@example.com", "admin")));
            Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, SuiteDemo.Path, Token("demo-none", "demo.none@example.com", "viewer"))).StatusCode);
        }

        // An employee may ask whether the demo data is there, but not change it.
        var employee = Token("demo-employee", "demo.employee@example.com", "employee");
        await DemoAsync(await SendAsync(HttpMethod.Get, SuiteDemo.Path, employee));
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Delete })
        {
            var refused = await SendAsync(method, SuiteDemo.Path + "?tz=Europe/Helsinki", employee);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("application/problem+json", refused.Content.Headers.ContentType!.MediaType);
        }

        var badZone = await SendAsync(HttpMethod.Post, SuiteDemo.Path + "?tz=Europe/Nowhere", Token("demo-admin", "demo.admin@example.com", "admin"));
        Assert.Equal(HttpStatusCode.BadRequest, badZone.StatusCode);
        Assert.Equal("no-store", badZone.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task An_administrator_adds_and_removes_the_demo_data_for_the_suite()
    {
        var admin = Token("demo-boss", "demo.boss@example.com", "admin");
        int realUsers, realBookings;
        await using (var db = await DbAsync())
        {
            (realUsers, realBookings) = (await db.Users.CountAsync(u => !u.IsDemo), await db.Bookings.CountAsync(b => !b.IsDemo));
        }

        var (present, items) = await DemoAsync(await SendAsync(HttpMethod.Post, SuiteDemo.Path + "?tz=Europe/Helsinki", admin, "en"));
        Assert.True(present);
        Assert.True(items > 40, items.ToString(CultureInfo.InvariantCulture));
        Assert.Equal((true, items), await DemoAsync(await SendAsync(HttpMethod.Get, SuiteDemo.Path, admin)));
        // POST again: still one set.
        Assert.Equal((true, items), await DemoAsync(await SendAsync(HttpMethod.Post, SuiteDemo.Path, admin, "en")));
        // In Finnish: the English sample data has the equipment under its English names, so the demo adds its own.
        var (_, finnish) = await DemoAsync(await SendAsync(HttpMethod.Post, SuiteDemo.Path, admin, "fi"));
        Assert.Equal((true, finnish), await DemoAsync(await SendAsync(HttpMethod.Get, SuiteDemo.Path, admin)));
        await using (var db = await DbAsync())
        {
            Assert.Equal(finnish, await db.Users.CountAsync(u => u.IsDemo) + await db.Resources.CountAsync(r => r.IsDemo)
                + await db.Equipment.CountAsync(e => e.IsDemo) + await db.BookingSeries.CountAsync(s => s.IsDemo)
                + await db.Bookings.CountAsync(b => b.IsDemo) + await db.UnavailablePeriods.CountAsync(p => p.IsDemo));
            Assert.Equal(38, await db.Bookings.CountAsync(b => b.IsDemo));
            Assert.Equal(8, await db.Bookings.CountAsync(b => b.IsDemo && b.Title == "Viikkopalaveri"));
            Assert.False(await db.Bookings.AnyAsync(b => b.IsDemo && b.Title == "Weekly team meeting"));
            Assert.Equal(realUsers + 1, await db.Users.CountAsync(u => !u.IsDemo));
        }

        // The summary and today's feed show the administrator's demo bookings, and the cancellation as activity.
        var summary = await (await SendAsync(HttpMethod.Get, SuiteSummary.Path, admin, "en")).Content.ReadFromJsonAsync<JsonElement>();
        var values = summary.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("id").GetString()!, i => i.GetProperty("value").GetInt32());
        Assert.True(values["bookings_today"] > 0 && values["upcoming_7_days"] > 0, summary.ToString());
        var feed = await (await SendAsync(HttpMethod.Get, SuiteFeed.Path, admin, "en")).Content.ReadFromJsonAsync<JsonElement>();
        var feedItems = feed.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(feedItems, i => i.GetProperty("kind").GetString() == "agenda");
        var activity = Assert.Single(feedItems, i => i.GetProperty("kind").GetString() == "activity");
        Assert.Equal("Booking cancelled: Tuote-esittely asiakkaalle", activity.GetProperty("title").GetString());
        Assert.True(DateTimeOffset.Parse(activity.GetProperty("time").GetString()!, CultureInfo.InvariantCulture) <= DateTimeOffset.UtcNow);

        // A demo user's address cannot be used to sign in through single sign-on.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, SuiteSummary.Path, Token("demo-maija", "maija.virtanen@demo.invalid", "admin"))).StatusCode);

        Assert.Equal((false, 0), await DemoAsync(await SendAsync(HttpMethod.Delete, SuiteDemo.Path, admin)));
        Assert.Equal((false, 0), await DemoAsync(await SendAsync(HttpMethod.Get, SuiteDemo.Path, admin)));
        await using (var db = await DbAsync())
        {
            Assert.Equal(realUsers + 1, await db.Users.CountAsync());
            Assert.Equal(realBookings, await db.Bookings.CountAsync());
        }
        var after = await (await SendAsync(HttpMethod.Get, SuiteFeed.Path, admin)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(after.GetProperty("items").EnumerateArray());
    }
}
