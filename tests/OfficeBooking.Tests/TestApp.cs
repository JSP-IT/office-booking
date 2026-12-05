using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Tests;

public sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class RecordingNotifier : IBookingNotifier
{
    public ConcurrentQueue<(BookingChange Change, IReadOnlyList<int> Ids)> Changes { get; } = new();

    public void Enqueue(BookingChange change, IReadOnlyList<int> bookingIds) => Changes.Enqueue((change, bookingIds));
}

/// <summary>
/// The application's services on a fresh database of their own. SQLite by default; with OB_TEST_PROVIDER=postgres
/// and OB_TEST_POSTGRES set to a connection string, each test gets a new PostgreSQL database instead.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    /// <summary>Monday 22 March 2027, 08:00 in Helsinki (UTC+2). The clocks go forward on Sunday 28 March.</summary>
    public static readonly DateTimeOffset StartTime = new(2027, 3, 22, 6, 0, 0, TimeSpan.Zero);

    public static readonly DateOnly Monday = new(2027, 3, 22);

    private readonly ServiceProvider provider;
    private readonly string? sqlitePath;

    private TestApp(ServiceProvider provider, string? sqlitePath)
    {
        this.provider = provider;
        this.sqlitePath = sqlitePath;
    }

    public static bool UsesPostgres =>
        string.Equals(Environment.GetEnvironmentVariable("OB_TEST_PROVIDER"), "postgres", StringComparison.OrdinalIgnoreCase);

    public ManualTime Time => provider.GetRequiredService<ManualTime>();

    public RecordingNotifier Notifier => provider.GetRequiredService<RecordingNotifier>();

    public BookingService Bookings => provider.GetRequiredService<BookingService>();

    public CalendarService Calendar => provider.GetRequiredService<CalendarService>();

    public AdminService Admin => provider.GetRequiredService<AdminService>();

    public AccountService Accounts => provider.GetRequiredService<AccountService>();

    public SettingsService Settings => provider.GetRequiredService<SettingsService>();

    public IDbContextFactory<BookingDbContext> Db => provider.GetRequiredService<IDbContextFactory<BookingDbContext>>();

    public static async Task<TestApp> CreateAsync()
    {
        string? path = null;
        var values = new Dictionary<string, string?>();
        if (UsesPostgres)
        {
            var server = Environment.GetEnvironmentVariable("OB_TEST_POSTGRES")
                ?? throw new InvalidOperationException("Set OB_TEST_POSTGRES to a PostgreSQL connection string.");
            values["Database:Provider"] = "postgres";
            values["ConnectionStrings:Default"] = new NpgsqlConnectionStringBuilder(server) { Database = $"ob_test_{Guid.NewGuid():N}" }.ConnectionString;
        }
        else
        {
            path = Path.Combine(Path.GetTempPath(), $"ob-test-{Guid.NewGuid():N}.db");
            values["Database:Provider"] = "sqlite";
            values["ConnectionStrings:Default"] = $"Data Source={path};Pooling=False";
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBookingDatabase(config);
        services.AddSingleton(new ManualTime(StartTime));
        services.AddSingleton<TimeProvider>(sp => sp.GetRequiredService<ManualTime>());
        services.AddSingleton<RecordingNotifier>();
        services.AddSingleton<IBookingNotifier>(sp => sp.GetRequiredService<RecordingNotifier>());
        services.AddSingleton<SettingsService>();
        services.AddSingleton<BookingEvents>();
        services.AddSingleton<BookingService>();
        services.AddSingleton<CalendarService>();
        services.AddSingleton<AdminService>();
        services.AddSingleton<AccountService>();

        var app = new TestApp(services.BuildServiceProvider(), path);
        await using (var db = await app.Db.CreateDbContextAsync())
        {
            await db.Database.MigrateAsync();
        }
        app.Settings.Reload();
        return app;
    }

    public async Task<User> UserAsync(string name, UserRole role = UserRole.Employee)
    {
        var user = new User { Name = name, Email = $"{name.ToLowerInvariant()}@example.com", Role = role, Locale = "en" };
        AccountService.SetPassword(user, "correct-horse-battery");
        await using var db = await Db.CreateDbContextAsync();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    public async Task<Resource> ResourceAsync(string name, int capacity = 8, int? maxMinutes = null)
    {
        var resource = new Resource { Name = name, Capacity = capacity, MaxBookingMinutes = maxMinutes };
        await using var db = await Db.CreateDbContextAsync();
        db.Resources.Add(resource);
        await db.SaveChangesAsync();
        return resource;
    }

    public static Actor As(User user) => new(user.Id, user.IsAdmin);

    public static BookingRequest Request(Resource resource, DateOnly date, string start, string end, string title = "Meeting") => new()
    {
        ResourceId = resource.Id,
        Date = date,
        StartMinute = Minute(start),
        EndMinute = Minute(end),
        Title = title,
    };

    public static int Minute(string time) => (int.Parse(time[..2], System.Globalization.CultureInfo.InvariantCulture) * 60)
        + int.Parse(time[3..], System.Globalization.CultureInfo.InvariantCulture);

    public async ValueTask DisposeAsync()
    {
        await using (var db = await Db.CreateDbContextAsync())
        {
            await db.Database.EnsureDeletedAsync();
        }
        await provider.DisposeAsync();
        if (sqlitePath is not null)
        {
            foreach (var file in new[] { sqlitePath, sqlitePath + "-wal", sqlitePath + "-shm" })
            {
                File.Delete(file);
            }
        }
    }
}
