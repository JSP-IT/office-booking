using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Email;
using OfficeBooking.Suite;

namespace OfficeBooking.Tests;

public sealed partial class IsolatedModeTests
{
    /// <summary>Every setting that would connect out, and single sign-on as the only way in.</summary>
    private static Dictionary<string, string> Everything(string value = "true", int mailPort = 25)
    {
        var settings = FakeOidcProvider.Settings(localLogin: false);
        settings["SUITE_INTERNAL_URL"] = "http://portal.example.test";
        settings["Email:Host"] = "127.0.0.1";
        settings["Email:Port"] = mailPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        settings["Email:Password"] = "mail-password";
        settings["Email:From"] = "app@example.test";
        settings["ISOLATED_MODE"] = value;
        settings["Logging:LogLevel:Default"] = "Information";
        return settings;
    }

    private static SuiteSettings Load(Dictionary<string, string> settings) =>
        SuiteSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(settings!).Build());

    private static HttpClient Client(AppFactory app) => app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Antiforgery();

    private static async Task<string> TokenAsync(HttpClient client, string url)
    {
        var token = Antiforgery().Match(await client.GetStringAsync(url)).Groups[1].Value;
        Assert.NotEmpty(token);
        return token;
    }

    private static async Task<HttpClient> SignInAsync(AppFactory app, string email)
    {
        var client = Client(app);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = await TokenAsync(client, "/login"),
            ["Input.Email"] = email,
            ["Input.Password"] = SampleData.Password,
        });
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/login", form)).StatusCode);
        return client;
    }

    [Fact]
    public void Isolated_mode_wins_over_the_other_settings_and_false_changes_nothing()
    {
        var on = Load(Everything());
        Assert.Equal((true, false, true, false, false, ""), (on.Isolated, on.Enabled, on.LocalLogin, on.SuiteBarEnabled, on.KeepsTokens, on.SuiteUrl));
        Assert.Equal(
        [
            "AUTH_LOCAL_LOGIN", "Email__From", "Email__Host", "Email__Password", "OIDC_CLIENT_SECRET", "OIDC_ISSUER",
            "OIDC_PROVIDER_NAME", "SUITE_INTERNAL_URL", "SUITE_URL",
        ], on.Ignored.Order(StringComparer.Ordinal));

        var off = Load(Everything("false"));
        Assert.Equal((false, true, false, true), (off.Isolated, off.Enabled, off.LocalLogin, off.SuiteBarEnabled));
        Assert.Empty(off.Ignored);
        Assert.False(Load([]).Isolated);
        Assert.Contains("ISOLATED_MODE must be true or false", Assert.Throws<InvalidOperationException>(() => Load(Everything("ture"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_app_works_alone_with_every_outbound_setting_given()
    {
        var log = new Lines();
        await using var app = new AppFactory { Settings = Everything(), TestServices = s => s.AddLogging(l => l.AddProvider(log)) };
        var anonymous = Client(app);
        var login = await anonymous.GetStringAsync("/login");
        Assert.Contains("type=\"password\"", login, StringComparison.Ordinal);
        Assert.DoesNotContain("auth/oidc/login", login, StringComparison.Ordinal);
        foreach (var path in new[] { "/auth/oidc/login", "/api/suite/summary", "/api/suite/feed", "/api/suite/agenda", "/api/suite/notifications", "/api/suite/demo", "/api/suite/export" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(path)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.PostAsync(BackchannelLogout.Path, null)).StatusCode);

        // The log has the names of the ignored settings, never their values.
        var ignored = Assert.Single(log.All, l => l.StartsWith("Isolated mode", StringComparison.Ordinal));
        Assert.Contains("OIDC_ISSUER", ignored, StringComparison.Ordinal);
        foreach (var secret in new[] { "example.test", "127.0.0.1", "mail-password", FakeOidcProvider.ClientSecret })
        {
            Assert.DoesNotContain(secret, ignored, StringComparison.Ordinal);
        }

        // Administrators see the badge on every page and the reason in the settings.
        var admin = await SignInAsync(app, "admin@example.com");
        var settings = await admin.GetStringAsync("/admin/settings");
        Assert.Contains("isolated-badge\">Isolated<", settings, StringComparison.Ordinal);
        Assert.Contains("this app makes no outbound connections", settings, StringComparison.Ordinal);
        Assert.Contains("and email are off", settings, StringComparison.Ordinal);
        Assert.Contains("Off in isolated mode", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("suite.example.test", settings, StringComparison.Ordinal);
        Assert.Contains("isolated-badge", await admin.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.GetAsync(SuiteBarClient.Path)).StatusCode);
        Assert.DoesNotContain("isolated-badge", await (await SignInAsync(app, "employee@example.com")).GetStringAsync("/"), StringComparison.Ordinal);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = await TokenAsync(admin, "/"),
            ["language"] = "fi",
        });
        await admin.PostAsync("/language", form);
        settings = WebUtility.HtmlDecode(await admin.GetStringAsync("/admin/settings"));
        Assert.Contains("isolated-badge\">Eristetty<", settings, StringComparison.Ordinal);
        Assert.Contains("ei avaa yhteyksiä ulospäin", settings, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_connects_out_not_even_a_client_added_later_or_email()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        await using var app = new AppFactory { Settings = Everything(mailPort: port) };
        var clients = app.Services.GetRequiredService<IHttpClientFactory>();
        foreach (var name in new[] { SuiteBarClient.HttpClientName, "a client added later" })
        {
            using var client = clients.CreateClient(name);
            var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri($"http://127.0.0.1:{port}/")));
            Assert.Contains("Isolated mode", refused.Message, StringComparison.Ordinal);
        }

        // Email is off, so nothing is queued, and the transport would refuse too.
        Assert.False(app.Services.GetRequiredService<IOptions<EmailOptions>>().Value.Enabled);
        using var message = new MimeMessage();
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<IEmailTransport>().SendAsync(message, default));
        Assert.False(server.Pending());

        // The sign-in handlers have clients of their own, so they do not exist at all.
        Assert.Equal(["Cookies"], (await app.Services.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync()).Select(s => s.Name));
    }

    [Fact]
    public async Task When_everybody_used_single_sign_on_the_code_in_the_log_opens_the_setup()
    {
        await using var app = new AppFactory { Settings = Everything() };
        var client = Client(app);
        Assert.Equal("/login", (await client.GetAsync("/setup")).Headers.Location!.PathAndQuery);

        // The only administrator came from single sign-on, so nobody has a password that opens the settings.
        User ada;
        var databases = app.Services.GetRequiredService<IDbContextFactory<BookingDbContext>>();
        await using (var db = await databases.CreateDbContextAsync())
        {
            await db.Users.Where(u => u.Role == UserRole.Admin).ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Employee));
            ada = new User { Name = "Ada", Email = "ada@example.com", Role = UserRole.Admin, OidcSubject = "sub-ada", Locale = "en" };
            db.Users.Add(ada);
            await db.SaveChangesAsync();
        }
        Assert.Equal("/setup", (await client.GetAsync("/login")).Headers.Location!.PathAndQuery);

        async Task<HttpResponseMessage> SetUpAsync(string code)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "setup",
                ["__RequestVerificationToken"] = await TokenAsync(client, "/setup"),
                ["Input.Code"] = code,
                ["Input.Name"] = "Somebody",
                ["Input.Email"] = "ADA@example.com",
                ["Input.Password"] = SampleData.Password,
            });
            return await client.PostAsync("/setup", form);
        }
        foreach (var wrong in new[] { "", "0123456789abcdef01234567" })
        {
            var refused = await SetUpAsync(wrong);
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("The code is not correct", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        await using (var db = await databases.CreateDbContextAsync())
        {
            Assert.False((await db.Users.SingleAsync(u => u.Id == ada.Id)).HasPassword);
        }

        // The code is in the log at the start of an app in this state.
        var log = new Lines();
        await using (var restarted = app.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddLogging(l => l.AddProvider(log)))))
        {
            var code = restarted.Services.GetRequiredService<SetupCode>().Value;
            Assert.Single(log.All, l => l.Contains(code, StringComparison.Ordinal));
        }

        Assert.Equal(HttpStatusCode.Redirect, (await SetUpAsync(app.Services.GetRequiredService<SetupCode>().Value)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/admin/settings")).StatusCode);
        await using (var db = await databases.CreateDbContextAsync())
        {
            var user = await db.Users.SingleAsync(u => u.Email == "ada@example.com");
            Assert.Equal((ada.Id, "Ada", "sub-ada", true), (user.Id, user.Name, user.OidcSubject, user.HasPassword));
        }

        // Now there is an administrator, so the page is closed.
        Assert.Equal("/login", (await Client(app).GetAsync("/setup")).Headers.Location!.PathAndQuery);
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            All.Enqueue(formatter(state, exception));

        public void Dispose()
        {
        }
    }
}
