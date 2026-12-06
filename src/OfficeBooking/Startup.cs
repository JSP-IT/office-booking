using Microsoft.EntityFrameworkCore;
using OfficeBooking.Data;
using OfficeBooking.Scheduling;

namespace OfficeBooking;

public static class Startup
{
    /// <summary>Applies database migrations and, when asked to, adds the sample data to an empty database.</summary>
    public static async Task PrepareDatabaseAsync(IServiceProvider services, IConfiguration config)
    {
        var factory = services.GetRequiredService<IDbContextFactory<BookingDbContext>>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
        await using (var db = await factory.CreateDbContextAsync())
        {
            if (config.GetValue("Database:Migrate", true))
            {
                if (db.Database.IsSqlite())
                {
                    var file = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
                    var folder = Path.GetDirectoryName(Path.GetFullPath(file));
                    if (!string.IsNullOrEmpty(folder))
                    {
                        Directory.CreateDirectory(folder);
                    }
                }
                await db.Database.MigrateAsync();
                if (db.Database.IsSqlite())
                {
                    // Write-ahead logging lets pages read while a booking is being saved.
                    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                }
            }

            if (config.GetValue("Seed:SampleData", false) && !await db.Resources.AnyAsync())
            {
                var language = config["App:DefaultLanguage"] ?? "fi";
                await SampleData.SeedAsync(db, services.GetRequiredService<TimeProvider>(), language);
                Log.SampleDataAdded(logger);
            }
        }
        services.GetRequiredService<SettingsService>().Reload();
    }
}
