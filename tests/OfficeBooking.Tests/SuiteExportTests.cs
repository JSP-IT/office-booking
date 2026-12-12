using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;
using OfficeBooking.Suite;
using static OfficeBooking.Tests.TestApp;

namespace OfficeBooking.Tests;

/// <summary>Export and import on the application's services, with SQLite or PostgreSQL (see <see cref="TestApp"/>).</summary>
public sealed class SuiteExportDataTests : IAsyncLifetime
{
    private TestApp source = null!;
    private TestApp target = null!;

    public async ValueTask InitializeAsync()
    {
        source = await CreateAsync();
        target = await CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await source.DisposeAsync();
        await target.DisposeAsync();
    }

    private static async Task<JsonNode> ExportAsync(TestApp app)
    {
        await using var db = await app.Db.CreateDbContextAsync();
        var document = await SuiteExportData.ExportAsync(db, app.Time.Now);
        return JsonSerializer.SerializeToNode(document, SuiteExportData.Json)!;
    }

    private static string WithoutExportedAt(JsonNode document)
    {
        var copy = document.DeepClone().AsObject();
        copy.Remove("exportedAt");
        return copy.ToJsonString();
    }

    /// <summary>The checks of the import endpoint, on the document as it travels.</summary>
    private static ImportPlan Plan(JsonNode document)
    {
        var users = document["users"].Deserialize<List<ExportUser>>(SuiteExportData.Json)!;
        var data = document["data"].Deserialize<ExportData>(SuiteExportData.Json)!;
        return SuiteExportData.Validate(users, data);
    }

    private static Task<ImportOutcome> ImportAsync(TestApp app, JsonNode document, string exportId = "export-1") =>
        SuiteExportData.ImportAsync(app.Db, Plan(document), exportId, app.Time.Now.UtcDateTime);

    /// <summary>
    /// The sample data (people, equipment, resources, a weekly series, bookings, a resource's and the whole office's
    /// unavailable periods), changed settings and opening hours, a deactivated user, personal settings, a cancelled
    /// booking with notes, the suite's demo data and real records that refer to demo records.
    /// </summary>
    private static async Task FillAsync(TestApp app)
    {
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await SampleData.SeedAsync(db, app.Time, "en");
        }
        app.Settings.Reload();
        await app.Admin.SaveSettingsAsync(new Settings
        {
            OrganizationName = "Example Ltd",
            TimeZoneId = "Europe/Helsinki",
            ShowOrganizerNames = false,
            MaxDaysAhead = 90,
            RetentionDays = 400,
        });
        var hours = BookingDbContext.DefaultOpeningHours();
        var saturday = hours.Single(h => h.Day == DayOfWeek.Saturday);
        (saturday.IsOpen, saturday.OpensMinute, saturday.ClosesMinute) = (true, 9 * 60, 13 * 60);
        await app.Admin.SaveOpeningHoursAsync(hours);

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Users.Where(u => u.Email == "oliver@example.com").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
            await db.Users.Where(u => u.Email == "leo@example.com")
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Locale, "fi").SetProperty(u => u.EmailConfirmations, false));
            var admin = await db.Users.SingleAsync(u => u.Email == "admin@example.com");
            var booking = await db.Bookings.OrderBy(b => b.Id).Skip(3).FirstAsync();
            booking.Status = BookingStatus.Cancelled;
            booking.CancelledById = admin.Id;
            booking.CancelledUtc = app.Time.Now.UtcDateTime.AddHours(-2);
            booking.Notes = "Moved to next week.";
            booking.Sequence = 2;
            await db.SaveChangesAsync();
        }

        int helen;
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            helen = (await db.Users.SingleAsync(u => u.Email == "admin@example.com")).Id;
        }
        await DemoData.ReplaceAsync(app.Db, helen, app.Settings.Clock, "fi", default);

        await using (var db = await app.Db.CreateDbContextAsync())
        {
            var saimaa = await db.Resources.SingleAsync(r => r.Name == "Neuvotteluhuone Saimaa");
            var projector = await db.Resources.SingleAsync(r => r.Name == "Kannettava videotykki");
            var spruce = await db.Resources.Include(r => r.Equipment).SingleAsync(r => r.Name == "Meeting room Spruce");
            var maija = await db.Users.SingleAsync(u => u.Email == "maija.virtanen@demo.invalid");
            var juha = await db.Users.SingleAsync(u => u.Email == "juha.nieminen@demo.invalid");
            var series = await db.BookingSeries.SingleAsync(s => s.IsDemo);
            spruce.Equipment.Add(await db.Equipment.SingleAsync(e => e.Name == "Videoneuvottelu"));
            Booking Real(int resourceId, int organizerId, int day, string title)
            {
                var start = new DateTime(2027, 6, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(day);
                var booking = new Booking { ResourceId = resourceId, OrganizerId = organizerId, Title = title, StartUtc = start, EndUtc = start.AddHours(1) };
                db.Bookings.Add(booking);
                return booking;
            }
            var a = Real(saimaa.Id, helen, 0, "Helen in a demo room");
            var b = Real(spruce.Id, helen, 1, "Cancelled by a demo administrator");
            (b.Status, b.CancelledById, b.CancelledUtc) = (BookingStatus.Cancelled, maija.Id, app.Time.Now.UtcDateTime.AddDays(-3));
            Real(spruce.Id, juha.Id, 2, "Booked for a demo user");
            Real(spruce.Id, helen, 3, "In a demo series").SeriesId = series.Id;
            db.UnavailablePeriods.Add(new UnavailablePeriod { ResourceId = projector.Id, StartUtc = a.StartUtc, EndUtc = a.EndUtc, Reason = "Lent out" });
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task The_export_has_the_organisations_data_and_leaves_the_demo_data_out_as_its_removal_would()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);
        var json = document.ToJsonString();

        Assert.Equal(("office-booking", "office-booking-suite-export", 1), ((string)document["app"]!, (string)document["format"]!, (int)document["formatVersion"]!));
        foreach (var secret in new[] { "passwordHash", "securityStamp", "oidcSubject", "calendarFeedToken", "isDemo", "lastImportId", "maija" })
        {
            Assert.DoesNotContain(secret, json, StringComparison.OrdinalIgnoreCase);
        }

        // The demo user who organises a real booking stays, as when the demo data is removed.
        var users = document["users"]!.AsArray();
        Assert.Equal(["admin@example.com", "employee@example.com", "juha.nieminen@demo.invalid", "leo@example.com", "oliver@example.com", "sofia@example.com"],
            users.Select(u => (string)u!["email"]!));
        Assert.Equal(["u1", "u2", "u3", "u4", "u5", "u6"], users.Select(u => (string)u!["ref"]!));
        Assert.False((bool)users[4]!["active"]!);
        Assert.Equal("""{"locale":"fi","emailConfirmations":false}""", users[3]!["prefs"]!.ToJsonString());

        var data = document["data"]!;
        Assert.Equal("""{"organizationName":"Example Ltd","timeZoneId":"Europe/Helsinki","showOrganizerNames":false,"maxDaysAhead":90,"retentionDays":400}""",
            data["settings"]!.ToJsonString());
        var hours = data["openingHours"]!.AsArray();
        Assert.Equal(["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"], hours.Select(h => (string)h!["day"]!));
        Assert.Equal("""{"day":"saturday","isOpen":true,"opensMinute":540,"closesMinute":780}""", hours[6]!.ToJsonString());

        // Demo resources stay only where real bookings or periods need them; demo equipment, series and bookings do not.
        var resources = data["resources"]!.AsArray().Select(r => (string)r!["name"]!).ToList();
        Assert.Contains("Neuvotteluhuone Saimaa", resources);
        Assert.Contains("Kannettava videotykki", resources);
        Assert.DoesNotContain("Neuvotteluhuone Päijänne", resources);
        Assert.Equal(9 + 2, resources.Count);
        Assert.Equal(7, data["equipment"]!.AsArray().Count);
        var spruce = data["resources"]!.AsArray().Single(r => (string)r!["name"]! == "Meeting room Spruce")!;
        Assert.Equal(3, spruce["equipment"]!.AsArray().Count);
        Assert.Equal("meetingRoom", (string)spruce["type"]!);
        var series = Assert.Single(data["series"]!.AsArray())!;
        Assert.Equal("""["monday"]""", series["weekdays"]!.ToJsonString());

        var bookings = data["bookings"]!.AsArray();
        Assert.DoesNotContain(bookings, b => ((string)b!["title"]!).StartsWith("Viikkopalaveri", StringComparison.Ordinal));
        Assert.Null(bookings.Single(b => (string)b!["title"]! == "Cancelled by a demo administrator")!["cancelledBy"]);
        Assert.Null(bookings.Single(b => (string)b!["title"]! == "In a demo series")!["seriesId"]);
        Assert.Equal("u3", (string)bookings.Single(b => (string)b!["title"]! == "Booked for a demo user")!["organizer"]!);
        var cancelled = bookings.Single(b => (string?)b!["notes"] == "Moved to next week.")!;
        Assert.Equal(("cancelled", "u1", 2), ((string)cancelled["status"]!, (string)cancelled["cancelledBy"]!, (int)cancelled["sequence"]!));
        Assert.EndsWith("Z", (string)cancelled["start"]!, StringComparison.Ordinal);
        Assert.Equal(bookings.Select(b => (int)b!["id"]!).Order(), bookings.Select(b => (int)b!["id"]!));
        Assert.Equal(3, data["unavailablePeriods"]!.AsArray().Count);
        Assert.Equal("""{"resources":11,"equipment":7,"series":1,"bookings":""" + bookings.Count + ""","unavailablePeriods":3}""",
            document["counts"]!.ToJsonString());

        Assert.Equal(WithoutExportedAt(document), WithoutExportedAt(await ExportAsync(source)));
    }

    [Fact]
    public async Task A_round_trip_into_an_empty_app_gives_the_same_document()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);

        // The new installation has the administrator who runs the import, and example data.
        var helen = new User { Name = "Helen Admin", Email = "admin@example.com", Role = UserRole.Admin, Locale = "en" };
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            db.Users.Add(helen);
            await db.SaveChangesAsync();
        }
        await DemoData.ReplaceAsync(target.Db, helen.Id, target.Settings.Clock, "en", default);
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            Assert.Empty(await SuiteExportData.BlockingAsync(db));
        }

        var import = document.DeepClone();
        import["users"]![0]!["email"] = "Admin@Example.COM";
        var outcome = await ImportAsync(target, import, "f1e2d3c4-0000-4000-8000-000000000001");
        Assert.True(outcome.Succeeded);
        Assert.Equal((1, 5), (outcome.UsersMatched, outcome.UsersCreated));
        Assert.Equal(document["counts"]!.ToJsonString(), JsonSerializer.Serialize(outcome.Imported));
        target.Settings.Reload();

        Assert.Equal(WithoutExportedAt(document), WithoutExportedAt(await ExportAsync(target)));
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            Assert.Equal(0, await DemoData.CountAsync(db, default));
            Assert.Equal("f1e2d3c4-0000-4000-8000-000000000001", (await db.Settings.SingleAsync()).LastImportId);
            Assert.Equal(helen.Id, (await db.Users.SingleAsync(u => u.Email == "admin@example.com")).Id);
            var created = await db.Users.Where(u => u.Id != helen.Id).ToListAsync();
            Assert.All(created, u => Assert.Equal((false, null, null, UserRole.Employee), (u.HasPassword, u.OidcSubject, u.CalendarFeedToken, u.Role)));
        }
        Assert.Empty(target.Notifier.Changes);
        Assert.Equal(TimeSpan.FromHours(9), TimeSpan.FromMinutes(target.Settings.Current.Hours[DayOfWeek.Saturday].OpensMinute));

        // New records get ids after the imported ones, in every table.
        int Max(string kind) => document["data"]![kind]!.AsArray().Max(x => (int)x!["id"]!);
        var resource = await target.Admin.SaveResourceAsync(null, new ResourceForm { Name = "New room", Capacity = 4 });
        Assert.True(resource.Id > Max("resources"));
        await target.Admin.AddEquipmentAsync("Coffee machine");
        var emma = await target.UserAsync("Emma");
        var booking = await target.Bookings.CreateAsync(As(emma), Request(resource, Monday, "10:00", "11:00", "First new booking"));
        Assert.True(booking.Id > Max("bookings"));
        var weekly = await target.Bookings.CreateSeriesAsync(As(emma), Request(resource, Monday, "12:00", "13:00", "New series"),
            new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekdaySet.Monday, Monday.AddDays(14)), skipUnavailable: false);
        var painting = new PeriodForm
        {
            ResourceId = resource.Id,
            StartDate = Monday.AddDays(30),
            StartMinute = 600,
            EndDate = Monday.AddDays(30),
            EndMinute = 660,
            Reason = "Painting",
        };
        await target.Admin.AddPeriodAsync(As(helen), painting);
        await using (var db = await target.Db.CreateDbContextAsync())
        {
            Assert.True((await db.Equipment.SingleAsync(e => e.Name == "Coffee machine")).Id > Max("equipment"));
            Assert.True((await db.BookingSeries.MaxAsync(s => s.Id)) > Max("series"));
            Assert.True((await db.UnavailablePeriods.SingleAsync(p => p.Reason == "Painting")).Id > Max("unavailablePeriods"));
        }
        Assert.NotNull(weekly);

        // The app is no longer empty: a second import is refused and changes nothing.
        var again = await ImportAsync(target, document);
        Assert.False(again.Succeeded);
        Assert.Equal(12, again.Blocking["resources"]);
    }

    [Fact]
    public async Task An_app_with_data_of_its_own_refuses_the_import()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);
        await target.ResourceAsync("Our own room");
        var outcome = await ImportAsync(target, document);
        Assert.False(outcome.Succeeded);
        Assert.Equal("""{"resources":1}""", JsonSerializer.Serialize(outcome.Blocking));
        await using var db = await target.Db.CreateDbContextAsync();
        Assert.Equal((1, 0, 0), (await db.Resources.CountAsync(), await db.Users.CountAsync(), await db.Bookings.CountAsync()));
        Assert.Null((await db.Settings.SingleAsync()).LastImportId);
    }

    [Fact]
    public async Task A_document_that_is_not_valid_is_refused_before_anything_is_written()
    {
        await FillAsync(source);
        var document = await ExportAsync(source);
        void Refused(Action<JsonNode> change, string detail)
        {
            var copy = document.DeepClone();
            change(copy);
            var e = Assert.ThrowsAny<Exception>(() => Plan(copy));
            Assert.True(e is InvalidDocumentException or JsonException, e.ToString());
            Assert.Contains(detail, e.Message, StringComparison.Ordinal);
        }

        Refused(d => d["data"]!["bookings"]![0]!["resourceId"] = 999, "unknown resourceId 999");
        Refused(d => d["data"]!["bookings"]![0]!["organizer"] = "u99", "unknown user ref u99");
        Refused(d => d["data"]!["bookings"]![1]!["uid"] = d["data"]!["bookings"]![0]!["uid"]!.DeepClone(), "uid");
        Refused(d => d["data"]!["bookings"]![1]!["id"] = (int)d["data"]!["bookings"]![0]!["id"]!, "duplicate id");
        Refused(d =>
        {
            var first = d["data"]!["bookings"]![0]!;
            var copy = first.DeepClone();
            copy["id"] = 9999;
            copy["uid"] = Guid.NewGuid().ToString();
            d["data"]!["bookings"]!.AsArray().Add(copy);
        }, "overlap");
        Refused(d => d["data"]!["bookings"]![0]!["end"] = (string)d["data"]!["bookings"]![0]!["start"]!, "end must be after start");
        Refused(d => d["data"]!["bookings"]![0]!["status"] = "lost", "status");
        Refused(d => d["data"]!["resources"]![0]!["capacity"] = 0, "capacity");
        Refused(d => d["data"]!["resources"]![0]!["equipment"] = new JsonArray(555), "unknown equipment 555");
        Refused(d => d["data"]!["resources"]![1]!["name"] = (string)d["data"]!["resources"]![0]!["name"]!, "duplicate name");
        Refused(d => d["data"]!["settings"]!["timeZoneId"] = "Europe/Nowhere", "timeZoneId");
        Refused(d => d["data"]!["openingHours"]!.AsArray().RemoveAt(0), "seven days");
        Refused(d => d["data"]!["unavailablePeriods"]![0]!["resourceId"] = 777, "unknown resourceId 777");
        Refused(d => d["users"]![1]!["email"] = "ADMIN@example.com", "duplicate email");
        Refused(d => d["users"]![0]!["prefs"]!["locale"] = "sv", "locale");
        Refused(d => d["data"]!["bookings"]![0]!.AsObject().Remove("title"), "title");

        await using var db = await target.Db.CreateDbContextAsync();
        Assert.Equal((0, 0), (await db.Users.CountAsync(), await db.Resources.CountAsync()));
    }

    [Fact]
    public async Task Bookings_from_other_apps_keep_their_source_and_key_and_the_source_address_is_rewritten()
    {
        var emma = await source.UserAsync("Emma");
        var room = await source.ResourceAsync("Aalto");
        var fingerprint = new string('a', 64);
        var linked = await source.Bookings.CreateAsync(As(emma), Request(room, Monday, "10:00", "11:00", "Weekly meeting") with
        {
            Source = new BookingSource("meeting-minutes", "Weekly meeting 22.3.2027", "https://meetings.old.example/meetings/12"),
            Idempotency = new IdempotencyKey("meeting-minutes:meeting:12:booking:1", fingerprint),
        });
        await source.Bookings.CreateAsync(As(emma), Request(room, Monday, "12:00", "13:00", "Own booking"));
        var document = await ExportAsync(source);

        var exported = document["data"]!["bookings"]!.AsArray();
        Assert.Equal("""{"app":"meeting-minutes","title":"Weekly meeting 22.3.2027","url":"https://meetings.old.example/meetings/12"}""",
            exported[0]!["source"]!.ToJsonString());
        Assert.Equal($$"""{"by":"u1","key":"meeting-minutes:meeting:12:booking:1","fingerprint":"{{fingerprint}}"}""", exported[0]!["suiteKey"]!.ToJsonString());
        Assert.False(exported[1]!.AsObject().ContainsKey("source"));
        Assert.False(exported[1]!.AsObject().ContainsKey("suiteKey"));

        var body = new JsonObject
        {
            ["contract"] = 1,
            ["exportId"] = "export-2",
            ["document"] = document.DeepClone(),
            ["urlRewrites"] = new JsonArray(
                new JsonObject { ["from"] = "https://meetings.old.example", ["to"] = "https://meetings.new.example" },
                new JsonObject { ["from"] = "https://meetings.old.example/meetings/", ["to"] = "https://minutes.example/m/" }),
        };
        using var parsed = JsonDocument.Parse(body.ToJsonString());
        var (request, _) = SuiteExport.Read(parsed.RootElement);
        Assert.NotNull(request);
        Assert.True((await SuiteExportData.ImportAsync(target.Db, request.Value.Plan, request.Value.ExportId, target.Time.Now.UtcDateTime)).Succeeded);

        await using (var db = await target.Db.CreateDbContextAsync())
        {
            var imported = await db.Bookings.SingleAsync(b => b.Id == linked.Id);
            var owner = await db.Users.SingleAsync(u => u.Email == "emma@example.com");
            // The longest matching address wins.
            Assert.Equal(("meeting-minutes", "Weekly meeting 22.3.2027", "https://minutes.example/m/12"), (imported.SourceApp, imported.SourceTitle, imported.SourceUrl));
            Assert.Equal(("meeting-minutes:meeting:12:booking:1", owner.Id, fingerprint), (imported.SuiteKey, imported.SuiteKeyOwnerId, imported.SuiteFingerprint));
        }

        void Refused(Action<JsonNode> change, string detail)
        {
            var copy = document.DeepClone();
            change(copy);
            var e = Assert.Throws<InvalidDocumentException>(() => Plan(copy));
            Assert.Contains(detail, e.Message, StringComparison.Ordinal);
        }
        Refused(d => d["data"]!["bookings"]![0]!["source"]!["url"] = "javascript:alert(1)", "source.url");
        Refused(d => d["data"]!["bookings"]![0]!["source"]!["app"] = "Meeting Minutes", "source.app");
        Refused(d => d["data"]!["bookings"]![0]!["suiteKey"]!["by"] = "u9", "unknown user ref u9");
        Refused(d => d["data"]!["bookings"]![0]!["suiteKey"]!["key"] = "a key with spaces", "suiteKey.key");
        Refused(d => d["data"]!["bookings"]![0]!["suiteKey"]!["fingerprint"] = "abc", "suiteKey.fingerprint");
        Refused(d => d["data"]!["bookings"]![1]!["suiteKey"] = d["data"]!["bookings"]![0]!["suiteKey"]!.DeepClone(), "duplicate suiteKey");
    }
}

/// <summary>The endpoints, on the running application with single sign-on (SQLite).</summary>
public sealed class SuiteExportTests : IAsyncDisposable
{
    private readonly FakeOidcProvider provider = new();
    private readonly List<AppFactory> apps = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var app in apps)
        {
            await app.DisposeAsync();
        }
        provider.Dispose();
    }

    private AppFactory App(bool sampleData)
    {
        var settings = FakeOidcProvider.Settings(localLogin: false);
        settings["Seed:SampleData"] = sampleData ? "true" : "false";
        var app = new AppFactory { Provider = provider, Settings = settings };
        apps.Add(app);
        return app;
    }

    private string Token(string subject = "export-boss", string role = "admin") =>
        provider.Sign(FakeOidcProvider.Person(subject, subject + "@example.com", role));

    private static async Task<HttpResponseMessage> SendAsync(AppFactory app, HttpMethod method, string path, string? token, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await SingleSignOnTests.Client(app).SendAsync(request);
    }

    private async Task<string> ExportAsync(AppFactory app)
    {
        var response = await SendAsync(app, HttpMethod.Get, SuiteExport.ExportPath, Token());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<JsonElement> StatusAsync(AppFactory app)
    {
        var response = await SendAsync(app, HttpMethod.Get, SuiteExport.ImportPath, Token());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<HttpResponseMessage> ImportAsync(AppFactory app, JsonNode document, JsonArray? rewrites = null)
    {
        var body = new JsonObject { ["contract"] = 1, ["exportId"] = "0b7f9a52-6f0a-4c43-a1a8-3d4c8f1e2a90", ["document"] = document.DeepClone(), ["urlRewrites"] = rewrites };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        return await SendAsync(app, HttpMethod.Post, SuiteExport.ImportPath, Token(), content);
    }

    private static string WithoutExportedAt(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("exportedAt");
        return node.ToJsonString();
    }

    [Fact]
    public async Task Export_and_import_need_an_administrator_and_are_off_without_single_sign_on()
    {
        var app = App(sampleData: false);
        var endpoints = new[] { (HttpMethod.Get, SuiteExport.ExportPath), (HttpMethod.Get, SuiteExport.ImportPath), (HttpMethod.Post, SuiteExport.ImportPath) };
        foreach (var (method, path) in endpoints)
        {
            var missing = await SendAsync(app, method, path, null);
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
            Assert.Equal("Bearer", missing.Headers.WwwAuthenticate.Single().Scheme);
            var refused = await SendAsync(app, method, path, Token("export-employee", "employee"));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal("no-store", refused.Headers.CacheControl!.ToString());
        }

        var plain = new AppFactory();
        apps.Add(plain);
        foreach (var (method, path) in endpoints)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(plain, method, path, Token())).StatusCode);
        }
    }

    [Fact]
    public async Task The_suite_moves_the_data_to_an_empty_app()
    {
        var source = App(sampleData: true);
        var exported = await ExportAsync(source);
        var document = JsonNode.Parse(exported)!;
        Assert.Equal(1, (int)document["contract"]!);
        Assert.Matches(@"^\d+\.\d+\.\d+$", (string)document["appVersion"]!);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", (string)document["exportedAt"]!);

        var target = App(sampleData: false);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(target, HttpMethod.Post, SuiteDemo.Path, Token())).StatusCode);
        var before = await StatusAsync(target);
        const string Empty = """{"contract":1,"app":"office-booking","empty":true,"blocking":{},"demo":true,"accepts":[{"format":"office-booking-suite-export","formatVersions":[1]}],"importedFrom":null}""";
        Assert.Equal(Empty, before.GetRawText());

        // A refused document changes nothing.
        var newer = document.DeepClone();
        newer["formatVersion"] = 2;
        var unsupported = await ImportAsync(target, newer);
        Assert.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode);
        Assert.Equal("""{"error":"unsupported_format"}""", (await unsupported.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        var broken = document.DeepClone();
        broken["data"]!["bookings"]![0]!["resourceId"] = 999;
        var invalid = await ImportAsync(target, broken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_document", problem.GetProperty("error").GetString());
        Assert.Contains("resourceId 999", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        var notJson = await SendAsync(target, HttpMethod.Post, SuiteExport.ImportPath, Token(), new StringContent("{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        var badRewrite = await ImportAsync(target, document, [new JsonObject { ["from"] = "booking.old.example", ["to"] = "https://booking.new.example" }]);
        Assert.Equal(HttpStatusCode.BadRequest, badRewrite.StatusCode);
        Assert.Equal(before.GetRawText(), (await StatusAsync(target)).GetRawText());

        // The URL rewrites change only the addresses of the bookings' sources in other apps; the sample data has none.
        var response = await ImportAsync(target, document, [new JsonObject { ["from"] = "https://booking.old.example", ["to"] = "https://booking.new.example" }]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((1, "office-booking"), (answer.GetProperty("contract").GetInt32(), answer.GetProperty("app").GetString()));
        Assert.Equal(document["counts"]!.ToJsonString(), answer.GetProperty("imported").GetRawText());
        Assert.Equal("""{"matched":1,"created":5}""", answer.GetProperty("users").GetRawText());

        var after = await StatusAsync(target);
        Assert.False(after.GetProperty("empty").GetBoolean());
        Assert.False(after.GetProperty("demo").GetBoolean());
        Assert.Equal("0b7f9a52-6f0a-4c43-a1a8-3d4c8f1e2a90", after.GetProperty("importedFrom").GetString());
        Assert.Equal(WithoutExportedAt(exported), WithoutExportedAt(await ExportAsync(target)));

        // The settings are in use at once, and a second import is refused.
        Assert.Equal("Example Ltd", target.Services.GetRequiredService<SettingsService>().Current.Settings.OrganizationName);
        var conflict = await ImportAsync(target, document);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var refusal = await conflict.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("not_empty", refusal.GetProperty("error").GetString());
        Assert.Equal((int)document["counts"]!["bookings"]!, refusal.GetProperty("blocking").GetProperty("bookings").GetInt32());

        // An imported person is linked at their first single sign-on.
        var employee = await SendAsync(target, HttpMethod.Get, SuiteSummary.Path, provider.Sign(FakeOidcProvider.Person("emma-sso", "employee@example.com", "employee")));
        Assert.Equal(HttpStatusCode.OK, employee.StatusCode);
        await using var db = await target.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync();
        Assert.Equal("emma-sso", (await db.Users.SingleAsync(u => u.Email == "employee@example.com")).OidcSubject);
    }
}
