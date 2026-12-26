using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Auth;
using OfficeBooking.Components.Layout;
using OfficeBooking.Data;
using OfficeBooking.Localization;
using OfficeBooking.Suite;

namespace OfficeBooking.Tests;

public sealed class SuiteBarParseTests
{
    private const string Suite = "https://apps.example.com";

    private static SuiteBarAnswer? Parse(string json) => SuiteBarClient.Parse(JsonSerializer.Deserialize<JsonElement>(json), Suite);

    [Fact]
    public void A_valid_answer_is_kept_and_the_text_stays_plain_text()
    {
        var bar = Parse("""
            {"contract": 1, "unread": 3, "unreadText": "3 unread", "complete": false, "panelUrl": "https://apps.example.com/notifications?x=1",
             "messages": [{"id": 7, "severity": "warning", "text": "Break on <b>Saturday</b>\n8–10.", "link": "https://status.example.com/", "ends": "2026-12-13T08:00:00Z"},
                          {"id": 8, "severity": "danger", "text": "Welcome", "link": null}]}
            """)!;
        Assert.Equal((3, "3 unread", false, "https://apps.example.com/notifications?x=1", "3"), (bar.Unread, bar.UnreadText, bar.Complete, bar.PanelUrl, bar.Badge));
        Assert.Equal([new SuiteBarMessage(7, "warning", "Break on <b>Saturday</b> 8–10.", "https://status.example.com/"), new SuiteBarMessage(8, "info", "Welcome", null)],
            bar.Messages);
        Assert.Equal("99+", (bar with { Unread = 100 }).Badge);
        Assert.Equal("99", (bar with { Unread = 99 }).Badge);
        Assert.True(Parse("""{"contract": 1, "unread": 0, "unreadText": "0 unread"}""")!.Complete);
    }

    [Theory]
    [InlineData("""{"contract": 2, "unread": 1, "unreadText": "1 unread"}""")]
    [InlineData("""{"unread": 1, "unreadText": "1 unread"}""")]
    [InlineData("""{"contract": 1, "unread": -1, "unreadText": "x"}""")]
    [InlineData("""{"contract": 1, "unread": 1.5, "unreadText": "x"}""")]
    [InlineData("""{"contract": 1, "unread": "1", "unreadText": "x"}""")]
    [InlineData("""{"contract": 1, "unread": 1}""")]
    [InlineData("""{"contract": 1, "unread": 1, "unreadText": " "}""")]
    [InlineData("""{"contract": 1, "unread": 1, "unreadText": "this text is far longer than forty characters"}""")]
    [InlineData("""[]""")]
    public void An_answer_that_does_not_fit_gives_no_bar(string json) => Assert.Null(Parse(json));

    [Fact]
    public void Messages_that_do_not_fit_are_left_out_and_bad_links_dropped()
    {
        var many = string.Join(",", Enumerable.Range(1, 15).Select(i => $$"""{"id": {{i + 100}}, "severity": "info", "text": "Message {{i}}"}"""));
        var bar = Parse($$"""
            {"contract": 1, "unread": 0, "unreadText": "0 unread", "panelUrl": "https://apps.example.com.evil.example/notifications",
             "messages": [{"id": 0, "text": "zero"}, {"id": -3, "text": "negative"}, {"id": "4", "text": "string id"}, {"id": 5, "text": ""},
                          {"id": 6, "text": "{{new string('x', 501)}}"}, {"id": 9, "text": "javascript link", "link": "javascript:alert(1)"},
                          {"id": 9, "text": "the same id again"}, {{many}}]}
            """)!;
        Assert.Equal($"{Suite}/notifications", bar.PanelUrl);
        Assert.Equal(10, bar.Messages.Count);
        Assert.Equal(new SuiteBarMessage(9, "info", "javascript link", null), bar.Messages[0]);
        Assert.Equal(Enumerable.Range(101, 9).Select(i => (long)i), bar.Messages.Skip(1).Select(m => m.Id));
    }

    [Theory]
    [InlineData("https://apps.example.com/notifications", true)]
    [InlineData("https://apps.example.com", true)]
    [InlineData("https://apps.example.com.evil.example/notifications", false)]
    [InlineData("https://other.example.com/notifications", false)]
    [InlineData("/notifications", false)]
    [InlineData("javascript:alert(1)", false)]
    public void The_panel_link_must_be_under_the_suite_address(string url, bool under) => Assert.Equal(under, SuiteBarClient.IsUnder(url, Suite));

    private static SuiteSettings Load(Dictionary<string, string?> values) =>
        SuiteSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void The_bar_needs_single_sign_on_and_the_suite_url_and_calls_the_internal_address()
    {
        var sso = FakeOidcProvider.Settings(localLogin: true).ToDictionary(kv => kv.Key, kv => (string?)kv.Value);
        sso.Remove("SUITE_URL");
        Assert.False(Load(new(sso)).SuiteBarEnabled);
        Assert.False(Load(new(sso)).KeepsTokens);
        Assert.False(Load(new() { ["SUITE_URL"] = "https://apps.example.com" }).SuiteBarEnabled);
        Assert.False(Load(new() { ["SUITE_URL"] = "https://apps.example.com" }).KeepsTokens);

        var bar = Load(new(sso) { ["SUITE_URL"] = "https://apps.example.com/" });
        Assert.Equal((true, true, "https://apps.example.com"), (bar.SuiteBarEnabled, bar.KeepsTokens, bar.SuiteApiUrl));
        var inside = Load(new(sso) { ["SUITE_URL"] = "https://apps.example.com", ["SUITE_INTERNAL_URL"] = " http://portal:8080/ " });
        Assert.Equal(("http://portal:8080", "https://apps.example.com"), (inside.SuiteApiUrl, inside.SuiteUrl));

        var e = Assert.Throws<InvalidOperationException>(() => Load(new(sso) { ["SUITE_URL"] = "https://apps.example.com", ["SUITE_INTERNAL_URL"] = "portal:8080" }));
        Assert.Contains("SUITE_INTERNAL_URL must start with", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("  Two\r\n lines\t and\a a bell ", "Two lines and a bell")]
    [InlineData("\n\n", "")]
    [InlineData("<b>kept as text</b>", "<b>kept as text</b>")]
    public void Texts_become_one_line_of_plain_text(string text, string expected) => Assert.Equal(expected, SuiteBarClient.Clean(text));
}

/// <summary>The bell and the banners as the page shows them, rendered to HTML.</summary>
public sealed class SuiteBarMarkupTests
{
    private static async Task<string> RenderAsync<TComponent>(Dictionary<string, object?> parameters, string language)
        where TComponent : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton<Text>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var culture = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = Text.Culture(language);
        try
        {
            return await renderer.Dispatcher.InvokeAsync(async () =>
                (await renderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters))).ToHtmlString());
        }
        finally
        {
            CultureInfo.CurrentUICulture = culture;
        }
    }

    private static SuiteBarAnswer Bar(int unread, params SuiteBarMessage[] messages) =>
        new(unread, $"{unread} unread", true, "https://apps.example.com/notifications", messages);

    [Fact]
    public async Task The_bell_links_to_the_panel_with_its_name_and_the_unread_count_for_screen_readers()
    {
        var html = await RenderAsync<SuiteBell>(new() { ["Bar"] = Bar(3) }, "en");
        Assert.Contains("href=\"https://apps.example.com/notifications\"", html, StringComparison.Ordinal);
        Assert.Contains("<svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"", html, StringComparison.Ordinal);
        Assert.Contains("<span class=\"sr-only\">Notifications</span>", html, StringComparison.Ordinal);
        Assert.Contains("<span aria-hidden=\"true\">3</span><span class=\"sr-only\">, 3 unread</span>", html, StringComparison.Ordinal);

        var fi = WebUtility.HtmlDecode(await RenderAsync<SuiteBell>(new() { ["Bar"] = Bar(120) with { UnreadText = "120 lukematonta" } }, "fi"));
        Assert.Contains("<span class=\"sr-only\">Ilmoitukset</span>", fi, StringComparison.Ordinal);
        Assert.Contains("<span aria-hidden=\"true\">99+</span><span class=\"sr-only\">, 120 lukematonta</span>", fi, StringComparison.Ordinal);

        // Nothing unread: the bell without a badge.
        Assert.DoesNotContain("suite-bell-badge", await RenderAsync<SuiteBell>(new() { ["Bar"] = Bar(0) }, "en"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Banners_say_the_severity_in_words_and_show_the_text_escaped()
    {
        var messages = new[]
        {
            new SuiteBarMessage(7, "warning", "Break on <script>alert(1)</script> & more", "https://status.example.com/?a=1&b=2"),
            new SuiteBarMessage(8, "info", "New version", null),
        };
        var html = await RenderAsync<SuiteMessages>(new() { ["Messages"] = messages }, "en");
        Assert.Contains("<section class=\"suite-messages\" aria-label=\"Messages from the administrators\">", html, StringComparison.Ordinal);
        Assert.Contains("class=\"alert suite-message alert-warn\"", html, StringComparison.Ordinal);
        Assert.Contains("<strong>Warning:</strong>", html, StringComparison.Ordinal);
        Assert.Contains("Break on &lt;script&gt;alert(1)&lt;/script&gt; &amp; more", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://status.example.com/?a=1&amp;b=2\">Read more</a>", html, StringComparison.Ordinal);
        Assert.Contains("class=\"alert suite-message alert-info\"", html, StringComparison.Ordinal);
        Assert.Contains("<strong>Notice:</strong>", html, StringComparison.Ordinal);
        Assert.Equal(1, html.Split("Read more").Length - 1);
        Assert.Equal(2, html.Split(">Dismiss</button>").Length - 1);

        var fi = WebUtility.HtmlDecode(await RenderAsync<SuiteMessages>(new() { ["Messages"] = messages }, "fi"));
        foreach (var text in new[] { "aria-label=\"Ylläpitäjien tiedotteet\"", "<strong>Varoitus:</strong>", "<strong>Tiedote:</strong>", ">Lue lisää</a>", ">Sulje</button>" })
        {
            Assert.Contains(text, fi, StringComparison.Ordinal);
        }

        // No messages: no banner area at all.
        Assert.DoesNotContain("suite-messages", await RenderAsync<SuiteMessages>(new() { ["Messages"] = Array.Empty<SuiteBarMessage>() }, "en"), StringComparison.Ordinal);
    }
}

/// <summary>
/// The suite dashboard's <c>/api/suite-bar</c> in memory, reached through the app's HTTP client for the suite. Records
/// every request; a queued answer replaces the next default answer.
/// </summary>
public sealed class FakeDashboard : HttpMessageHandler
{
    public const string InternalUrl = "http://portal.internal.test";

    public const string DefaultAnswer = """
        {"contract": 1, "unread": 3, "unreadText": "3 unread", "complete": true, "panelUrl": "http://suite.example.test/notifications",
         "messages": [{"id": 7, "severity": "warning", "text": "Service break on <b>Saturday</b>.", "link": "https://status.example.com/", "ends": "2026-12-19T08:00:00Z"},
                      {"id": 8, "severity": "info", "text": "New version of the suite", "link": null}]}
        """;

    public sealed record Received(HttpMethod Method, Uri Url, string? Authorization, string? Language, string? Body = null, string? ContentType = null);

    /// <summary>The language the person has chosen in the suite, in the default answers; a <c>PUT</c> changes it.</summary>
    public string? Language { get; set; }

    public ConcurrentQueue<Received> Requests { get; } = new();

    public ConcurrentQueue<Func<CancellationToken, Task<HttpResponseMessage>>> Answers { get; } = new();

    public void Answer(HttpStatusCode status, string? json = null) => Answers.Enqueue(_ => Task.FromResult(Json(status, json)));

    public void Down() => Answers.Enqueue(_ => throw new HttpRequestException("Connection refused (test)."));

    public void Hang() => Answers.Enqueue(async ct =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return Json(HttpStatusCode.OK, DefaultAnswer);
    });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Yield();
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Enqueue(new Received(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
            request.Headers.AcceptLanguage.Count > 0 ? request.Headers.AcceptLanguage.ToString() : null, body, request.Content?.Headers.ContentType?.ToString()));
        if (Answers.TryDequeue(out var answer))
        {
            return await answer(cancellationToken);
        }

        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/api/suite-bar")
        {
            return Json(HttpStatusCode.OK, Language is null ? DefaultAnswer : DefaultAnswer.Replace("{\"contract\": 1,", $"{{\"contract\": 1, \"language\": \"{Language}\",", StringComparison.Ordinal));
        }
        if (request.Method == HttpMethod.Put && path == "/api/suite-bar/language")
        {
            Language = JsonSerializer.Deserialize<JsonElement>(body!).GetProperty("language").GetString();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (request.Method == HttpMethod.Post && path.StartsWith("/api/suite-bar/messages/", StringComparison.Ordinal) && path.EndsWith("/dismiss", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        return Json(HttpStatusCode.NotFound, """{"error": "not_found", "message": "Not found."}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string? json) =>
        new(status) { Content = new StringContent(json ?? string.Empty, Encoding.UTF8, "application/json") };
}

/// <summary>The app with single sign-on (and passwords), SUITE_URL and SUITE_INTERNAL_URL, the fake provider, a fake dashboard and a clock the tests move.</summary>
public sealed class SuiteBarFixture : IAsyncDisposable
{
    public FakeOidcProvider Provider { get; } = new();

    public FakeDashboard Dashboard { get; } = new();

    public ManualTime Clock { get; } = new(DateTimeOffset.UtcNow);

    public AppFactory App { get; }

    public SuiteBarFixture()
    {
        var settings = FakeOidcProvider.Settings(localLogin: true);
        settings["SUITE_INTERNAL_URL"] = FakeDashboard.InternalUrl + "/";
        App = new AppFactory { Provider = Provider, Settings = settings, Dashboard = Dashboard, Clock = Clock };
    }

    public async ValueTask DisposeAsync()
    {
        await App.DisposeAsync();
        Provider.Dispose();
        Dashboard.Dispose();
    }
}

public sealed class SuiteBarTests : IClassFixture<SuiteBarFixture>
{
    private readonly SuiteBarFixture fixture;
    private readonly FakeOidcProvider provider;
    private readonly FakeDashboard dashboard;

    public SuiteBarTests(SuiteBarFixture fixture)
    {
        this.fixture = fixture;
        provider = fixture.Provider;
        dashboard = fixture.Dashboard;
        dashboard.Requests.Clear();
        dashboard.Answers.Clear();
        provider.RefuseRefresh = false;
        provider.RefreshDelay = TimeSpan.Zero;
        provider.AccessTokenSeconds = 300;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SuiteBarClient Bar => fixture.App.Services.GetRequiredService<SuiteBarClient>();

    private SuiteTokenStore Store => fixture.App.Services.GetRequiredService<SuiteTokenStore>();

    /// <summary>The session as the app reads it from the session cookie that a response sets.</summary>
    internal static AuthenticationTicket Session(AppFactory app, HttpResponseMessage response)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
        var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        return options.TicketDataFormat.Unprotect(options.CookieManager.GetRequestCookie(http, options.Cookie.Name!))!;
    }

    /// <summary>Signs in with single sign-on and returns the client and the signed-in person as the app sees them.</summary>
    private async Task<(HttpClient Client, ClaimsPrincipal User)> SignInAsync(string subject)
    {
        var (client, callback) = await SingleSignOnTests.SignInAsync(fixture.App, provider, FakeOidcProvider.Person(subject, subject + "@example.com", "employee"));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var user = Session(fixture.App, callback).Principal;
        dashboard.Requests.Clear();
        return (client, user);
    }

    private static async Task<string> AntiforgeryAsync(HttpClient client)
    {
        var page = await client.GetStringAsync(new Uri("/bookings", UriKind.Relative), Ct);
        return SingleSignOnTests.Antiforgery().Match(page).Groups[1].Value;
    }

    [Fact]
    public async Task The_bar_comes_from_the_internal_address_with_the_persons_token_and_is_kept_for_a_minute()
    {
        var (_, user) = await SignInAsync("bar-keep");
        // SUITE_URL with single sign-on is enough for the session to keep its tokens.
        Assert.NotNull(user.FindFirstValue(SuiteTokenStore.SessionClaim));
        var token = provider.AccessTokens.Last();

        var bar = await Bar.GetAsync(user, "fi", Ct);

        Assert.NotNull(bar);
        Assert.Equal((3, "3 unread", "http://suite.example.test/notifications"), (bar.Unread, bar.UnreadText, bar.PanelUrl));
        Assert.Equal([7L, 8L], bar.Messages.Select(m => m.Id));
        Assert.Equal("Service break on <b>Saturday</b>.", bar.Messages[0].Text);
        var request = Assert.Single(dashboard.Requests);
        Assert.Equal((HttpMethod.Get, $"{FakeDashboard.InternalUrl}/api/suite-bar", "Bearer " + token, "fi"),
            (request.Method, request.Url.AbsoluteUri, request.Authorization, request.Language));

        // The same session asks again within a minute: no new call. Another language is asked on its own.
        Assert.Same(bar, await Bar.GetAsync(user, "fi", Ct));
        Assert.Single(dashboard.Requests);
        await Bar.GetAsync(user, "en", Ct);
        Assert.Equal(2, dashboard.Requests.Count);
        fixture.Clock.Now += TimeSpan.FromSeconds(61);
        await Bar.GetAsync(user, "fi", Ct);
        Assert.Equal(3, dashboard.Requests.Count);

        // A dismissal is forwarded with the token and forgets the kept answers.
        await Bar.DismissAsync(user, 7, "fi", Ct);
        var dismissal = dashboard.Requests.Last();
        Assert.Equal((HttpMethod.Post, $"{FakeDashboard.InternalUrl}/api/suite-bar/messages/7/dismiss", "Bearer " + token),
            (dismissal.Method, dismissal.Url.AbsoluteUri, dismissal.Authorization));
        await Bar.GetAsync(user, "fi", Ct);
        Assert.Equal(5, dashboard.Requests.Count);
    }

    [Fact]
    public async Task Without_stored_tokens_there_is_no_bar_and_no_call()
    {
        var (_, user) = await SignInAsync("bar-without");

        // A password session, or one from before a restart: no session id, or one the store does not know.
        var password = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id().ToString(CultureInfo.InvariantCulture))],
            CookieAuthenticationDefaults.AuthenticationScheme));
        Assert.Null(await Bar.GetAsync(password, "en", Ct));
        var unknown = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id().ToString(CultureInfo.InvariantCulture)), new Claim(SuiteTokenStore.SessionClaim, "unknown-session")],
            CookieAuthenticationDefaults.AuthenticationScheme));
        Assert.Null(await Bar.GetAsync(unknown, "en", Ct));
        await Bar.DismissAsync(unknown, 7, "en", Ct);

        // The session id of another person does not give their tokens.
        var other = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "999999"), new Claim(SuiteTokenStore.SessionClaim, user.FindFirstValue(SuiteTokenStore.SessionClaim)!)],
            CookieAuthenticationDefaults.AuthenticationScheme));
        Assert.Null(await Bar.GetAsync(other, "en", Ct));
        Assert.Empty(dashboard.Requests);
    }

    [Theory]
    [InlineData("down")]
    [InlineData("500")]
    [InlineData("401")]
    [InlineData("garbage")]
    [InlineData("contract")]
    public async Task When_the_dashboard_fails_there_is_no_bar(string failure)
    {
        var (client, user) = await SignInAsync("bar-fail-" + failure);
        switch (failure)
        {
            case "down":
                dashboard.Down();
                break;
            case "500":
                dashboard.Answer(HttpStatusCode.InternalServerError, """{"error": "internal", "message": "Oops."}""");
                break;
            case "401":
                dashboard.Answer(HttpStatusCode.Unauthorized, """{"error": "invalid_token", "message": "No."}""");
                break;
            case "garbage":
                dashboard.Answer(HttpStatusCode.OK, "<html>not json</html>");
                break;
            default:
                dashboard.Answer(HttpStatusCode.OK, """{"contract": 2, "unread": 1, "unreadText": "1 unread"}""");
                break;
        }

        // The page's endpoint answers 204: no bell and no banner, and the pages work as before.
        var response = await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Single(dashboard.Requests);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/bookings", UriKind.Relative), Ct)).StatusCode);

        // A failed answer is kept for a minute too, so a dashboard in trouble is not asked again at once.
        Assert.Null(await Bar.GetAsync(user, "en", Ct));
        Assert.Single(dashboard.Requests);
    }

    [Fact]
    public async Task A_dashboard_that_does_not_answer_in_three_seconds_gives_no_bar()
    {
        var (_, user) = await SignInAsync("bar-slow");
        dashboard.Hang();
        var started = TimeProvider.System.GetTimestamp();

        Assert.Null(await Bar.GetAsync(user, "en", Ct));

        Assert.InRange(TimeProvider.System.GetElapsedTime(started), TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task An_expiring_token_is_refreshed_first_once_for_parallel_calls()
    {
        // The provider's access tokens live 20 seconds: each one expires within the 30-second margin at once.
        provider.AccessTokenSeconds = 20;
        provider.RefreshDelay = TimeSpan.FromMilliseconds(300);
        var (_, user) = await SignInAsync("bar-refresh");
        var signInToken = provider.AccessTokens.Last();
        var refreshes = provider.Refreshes;

        var tokens = await Task.WhenAll(Store.AccessTokenAsync(user, Ct), Store.AccessTokenAsync(user, Ct), Store.AccessTokenAsync(user, Ct));

        Assert.Equal(refreshes + 1, provider.Refreshes);
        Assert.All(tokens, t => Assert.Equal(provider.AccessTokens.Last(), t));
        Assert.NotEqual(signInToken, tokens[0]);

        // The bar uses a refreshed token too.
        Assert.NotNull(await Bar.GetAsync(user, "en", Ct));
        Assert.Equal(refreshes + 2, provider.Refreshes);
        Assert.Equal("Bearer " + provider.AccessTokens.Last(), Assert.Single(dashboard.Requests).Authorization);
    }

    [Fact]
    public async Task A_refused_refresh_gives_no_bar_and_discards_the_tokens()
    {
        provider.AccessTokenSeconds = 20;
        var (client, user) = await SignInAsync("bar-refused");
        provider.RefuseRefresh = true;

        Assert.Null(await Bar.GetAsync(user, "en", Ct));
        Assert.Empty(dashboard.Requests);

        // The tokens are gone: no new try, and no sign-in prompt: the page endpoint answers 204.
        provider.RefuseRefresh = false;
        var refreshes = provider.Refreshes;
        Assert.Null(await Store.AccessTokenAsync(user, Ct));
        Assert.Equal(refreshes, provider.Refreshes);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/bookings", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_failed_dismissal_is_ignored()
    {
        var (_, user) = await SignInAsync("bar-dismiss");
        dashboard.Down();
        await Bar.DismissAsync(user, 7, "en", Ct);
        dashboard.Answer(HttpStatusCode.NotFound, """{"error": "not_found", "message": "Unknown message."}""");
        await Bar.DismissAsync(user, 8, "en", Ct);
        Assert.Equal(2, dashboard.Requests.Count);
    }

    [Fact]
    public async Task The_page_endpoints_answer_the_signed_in_person_and_the_dismissal_needs_the_antiforgery_token()
    {
        var (client, _) = await SignInAsync("bar-page");

        var response = await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((3, "3 unread", true, "http://suite.example.test/notifications"), (body.GetProperty("unread").GetInt32(),
            body.GetProperty("unreadText").GetString(), body.GetProperty("complete").GetBoolean(), body.GetProperty("panelUrl").GetString()));
        var message = body.GetProperty("messages")[0];
        Assert.Equal((7, "warning", "Service break on <b>Saturday</b>.", "https://status.example.com/"), (message.GetProperty("id").GetInt32(),
            message.GetProperty("severity").GetString(), message.GetProperty("text").GetString(), message.GetProperty("link").GetString()));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("messages")[1].GetProperty("link").ValueKind);
        Assert.False(body.TryGetProperty("badge", out _));
        // The person's own language (English for this new user, from the app's default).
        Assert.Equal("en", dashboard.Requests.Single().Language);

        // Signed out: no bar, and no redirect to the sign-in page.
        var anonymous = await SingleSignOnTests.Client(fixture.App).GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NoContent, anonymous.StatusCode);
        Assert.True(anonymous.Headers.CacheControl!.NoStore);

        // The dismissal: refused without the antiforgery token, forwarded with it.
        var dismiss = new Uri(SuiteBarClient.Path + "/messages/7/dismiss", UriKind.Relative);
        using (var empty = new FormUrlEncodedContent([]))
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(dismiss, empty, Ct)).StatusCode);
        }
        Assert.DoesNotContain(dashboard.Requests, r => r.Method == HttpMethod.Post);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = await AntiforgeryAsync(client) });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(dismiss, form, Ct)).StatusCode);
        Assert.Contains(dashboard.Requests, r => r.Method == HttpMethod.Post && r.Url.AbsolutePath == "/api/suite-bar/messages/7/dismiss");

        // A dashboard that is down makes the dismissal fail quietly: still 204.
        dashboard.Down();
        using var again = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = await AntiforgeryAsync(client) });
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(new Uri(SuiteBarClient.Path + "/messages/8/dismiss", UriKind.Relative), again, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_language_change_keeps_the_tokens_and_signing_out_discards_them()
    {
        var (client, user) = await SignInAsync("bar-session");
        Assert.NotNull(await Store.AccessTokenAsync(user, Ct));

        // The language change gives a new session cookie for the same session: the bar is still there, in Finnish.
        using (var language = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = await AntiforgeryAsync(client),
            ["language"] = "fi",
            ["returnUrl"] = "/bookings",
        }))
        {
            var changed = await client.PostAsync(new Uri("/language", UriKind.Relative), language, Ct);
            Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
            Assert.Equal(user.FindFirstValue(SuiteTokenStore.SessionClaim), Session(fixture.App, changed).Principal.FindFirstValue(SuiteTokenStore.SessionClaim));
        }
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct)).StatusCode);
        Assert.Equal("fi", dashboard.Requests.Last().Language);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = await AntiforgeryAsync(client) });
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync(new Uri("/logout", UriKind.Relative), form, Ct)).StatusCode);
        Assert.Null(await Store.AccessTokenAsync(user, Ct));
    }

    [Fact]
    public async Task A_session_that_is_no_longer_valid_loses_its_tokens()
    {
        var (client, user) = await SignInAsync("bar-leaver");
        Assert.NotNull(await Store.AccessTokenAsync(user, Ct));
        await using (var db = await fixture.App.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>().CreateDbContextAsync(Ct))
        {
            await db.Users.Where(u => u.OidcSubject == "bar-leaver").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false), Ct);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync(new Uri("/bookings", UriKind.Relative), Ct)).StatusCode);
        Assert.Null(await Store.AccessTokenAsync(user, Ct));
    }

    [Fact]
    public async Task A_password_session_has_no_bar()
    {
        var client = SingleSignOnTests.Client(fixture.App);
        Assert.Equal(HttpStatusCode.Redirect, (await SuiteBarAppTests.PasswordSignInAsync(client, "oliver@example.com")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct)).StatusCode);
        Assert.Empty(dashboard.Requests);
    }
}

/// <summary>The suite bar in apps without the suite address or without single sign-on.</summary>
public sealed class SuiteBarAppTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<HttpResponseMessage> PasswordSignInAsync(HttpClient client, string email)
    {
        var page = await client.GetStringAsync(new Uri("/login", UriKind.Relative), Ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = SingleSignOnTests.Antiforgery().Match(page).Groups[1].Value,
            ["Input.Email"] = email,
            ["Input.Password"] = SampleData.Password,
        });
        return await client.PostAsync(new Uri("/login", UriKind.Relative), form, Ct);
    }

    [Fact]
    public async Task Without_the_suite_address_a_single_sign_on_session_keeps_no_tokens_and_has_no_bar()
    {
        using var provider = new FakeOidcProvider();
        using var dashboard = new FakeDashboard();
        var settings = FakeOidcProvider.Settings(localLogin: false);
        settings.Remove("SUITE_URL");
        await using var app = new AppFactory { Provider = provider, Settings = settings, Dashboard = dashboard };
        var (client, callback) = await SingleSignOnTests.SignInAsync(app, provider, FakeOidcProvider.Person("bar-alone", "bar-alone@example.com", "employee"));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Null(SuiteBarTests.Session(app, callback).Principal.FindFirstValue(SuiteTokenStore.SessionClaim));
        var sessions = app.Services.GetRequiredService<SuiteTokenStore>().Count;
        Assert.Equal(0, sessions);

        Assert.False(app.Services.GetRequiredService<SuiteBarClient>().Enabled);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct)).StatusCode);
        var page = await client.GetAsync(new Uri("/bookings", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain("suite-bell", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain("suite-link", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Empty(dashboard.Requests);
    }

    [Fact]
    public async Task Without_single_sign_on_there_is_no_bar()
    {
        using var dashboard = new FakeDashboard();
        await using var app = new AppFactory { Settings = new Dictionary<string, string> { ["SUITE_URL"] = "http://suite.example.test" }, Dashboard = dashboard };
        var client = SingleSignOnTests.Client(app);
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordSignInAsync(client, "employee@example.com")).StatusCode);

        Assert.False(app.Services.GetRequiredService<SuiteBarClient>().Enabled);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync(new Uri(SuiteBarClient.Path, UriKind.Relative), Ct)).StatusCode);
        // The link back to the dashboard stays as before.
        var page = await client.GetStringAsync(new Uri("/bookings", UriKind.Relative), Ct);
        Assert.Contains("href=\"http://suite.example.test/\"", page, StringComparison.Ordinal);
        Assert.Empty(dashboard.Requests);
    }
}
