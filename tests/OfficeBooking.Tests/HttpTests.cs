using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Data;
using OfficeBooking.Suite;

namespace OfficeBooking.Tests;

/// <summary>The running application with the sample data, on a SQLite file of its own.</summary>
public class AppFactory : WebApplicationFactory<Program>
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"ob-web-{Guid.NewGuid():N}.db");

    /// <summary>The tests sign in many times from the same address.</summary>
    protected virtual int SignInAttemptsPerMinute => 1000;

    /// <summary>More configuration, such as the single sign-on settings (OIDC_ISSUER and so on).</summary>
    public IDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>A fake single sign-on provider that answers the app's back-channel requests in memory.</summary>
    public FakeOidcProvider? Provider { get; init; }

    /// <summary>A fake suite dashboard, reached through the app's HTTP client for the suite.</summary>
    public HttpMessageHandler? Dashboard { get; init; }

    /// <summary>More test services, such as a log.</summary>
    public Action<IServiceCollection>? TestServices { get; init; }

    /// <summary>The app's clock, to let answers and tokens expire.</summary>
    public TimeProvider? Clock { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureTestServices(services =>
        {
            if (Dashboard is { } dashboard)
            {
                services.AddHttpClient(SuiteBarClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => dashboard);
            }
            if (Clock is { } clock)
            {
                services.AddSingleton(clock);
            }
            TestServices?.Invoke(services);
        });
        builder.UseEnvironment("Production");
        builder.UseSetting("Database:Provider", "sqlite");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={path};Pooling=False");
        builder.UseSetting("Seed:SampleData", "true");
        builder.UseSetting("App:DefaultLanguage", "en");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Security:SignInAttemptsPerMinute", SignInAttemptsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
        if (Provider is { } provider)
        {
            builder.ConfigureTestServices(services =>
            {
                services.Configure<OpenIdConnectOptions>(SingleSignOn.Scheme, o => o.BackchannelHttpHandler = provider);
                services.Configure<JwtBearerOptions>(SingleSignOn.BearerScheme, o => o.BackchannelHttpHandler = provider);
            });
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            File.Delete(file);
        }
        GC.SuppressFinalize(this);
    }
}

public sealed partial class HttpTests(AppFactory factory) : IClassFixture<AppFactory>
{
    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Antiforgery();

    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = Client();
        var response = await SignInAsync(client, email, SampleData.Password);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    private static async Task<HttpResponseMessage> SignInAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetStringAsync("/login");
        var token = Antiforgery().Match(page).Groups[1].Value;
        Assert.NotEmpty(token);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["__RequestVerificationToken"] = token,
            ["Input.Email"] = email,
            ["Input.Password"] = password,
        });
        return await client.PostAsync("/login", form);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/calendar")]
    [InlineData("/bookings")]
    [InlineData("/admin/users")]
    public async Task Pages_require_signing_in(string url)
    {
        var response = await Client().GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/login", response.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exports_require_signing_in()
    {
        var response = await Client().GetAsync("/account/data.json");

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_password_does_not_sign_in()
    {
        var client = Client();

        var response = await SignInAsync(client, "employee@example.com", "not-the-password");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The email address or password is wrong.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task Employees_can_use_the_booking_pages()
    {
        var client = await SignInAsync("employee@example.com");

        foreach (var url in new[] { "/", "/calendar?view=week", "/calendar?view=month", "/bookings", "/account" })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
        }
        var calendar = await client.GetAsync("/export/my-bookings.ics");
        Assert.Equal("text/calendar", calendar.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/admin/resources")]
    [InlineData("/admin/schedule")]
    [InlineData("/admin/users")]
    [InlineData("/admin/settings")]
    [InlineData("/admin/users/1/data.json")]
    [InlineData("/export/resources/1.ics")]
    public async Task Employees_are_forbidden_from_administration(string url)
    {
        var client = await SignInAsync("employee@example.com");

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Admins_can_open_administration()
    {
        var client = await SignInAsync("admin@example.com");

        foreach (var url in new[] { "/admin/resources", "/admin/resources/1", "/admin/schedule", "/admin/users", "/admin/users/2", "/admin/settings" })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task Personal_data_export_contains_only_the_signed_in_user()
    {
        var client = await SignInAsync("employee@example.com");

        var json = await client.GetStringAsync("/account/data.json");

        Assert.Contains("employee@example.com", json, StringComparison.Ordinal);
        Assert.DoesNotContain("admin@example.com", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PasswordHash", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_signed_in_users_language_wins_over_the_browsers()
    {
        var client = Client();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fi-FI");
        Assert.Contains("<html lang=\"fi\"", await client.GetStringAsync("/login"), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await SignInAsync(client, "employee@example.com", SampleData.Password)).StatusCode);
        var page = await client.GetStringAsync("/bookings");

        Assert.Contains("<html lang=\"en\"", page, StringComparison.Ordinal);
        Assert.Contains("My bookings", page, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/feed/not-a-real-token-at-all-0123456789.ics")]
    [InlineData("/feed/short.ics")]
    public async Task Unknown_calendar_feeds_are_not_found(string url)
    {
        var response = await Client().GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Responses_carry_security_headers()
    {
        var response = await Client().GetAsync("/login");

        Assert.Contains("default-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task Health_endpoint_reports_healthy()
    {
        var response = await Client().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

public sealed class StrictAppFactory : AppFactory
{
    protected override int SignInAttemptsPerMinute => 3;
}

public sealed class RateLimitTests(StrictAppFactory factory) : IClassFixture<StrictAppFactory>
{
    [Fact]
    public async Task Too_many_sign_in_attempts_are_refused()
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["Input.Email"] = "x@example.com" });
            statuses.Add((await client.PostAsync("/login", form)).StatusCode);
        }

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses.Take(3));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }
}
