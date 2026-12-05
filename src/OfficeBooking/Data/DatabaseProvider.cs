using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OfficeBooking.Data;

/// <summary>Chooses SQLite or PostgreSQL from the configuration and registers the matching context.</summary>
public static class DatabaseProvider
{
    public static void AddBookingDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = (configuration["Database:Provider"] ?? "sqlite").Trim().ToLowerInvariant();
        var connectionString = configuration.GetConnectionString("Default");

        switch (provider)
        {
            case "sqlite":
                connectionString ??= "Data Source=office-booking.db";
                services.AddDbContextFactory<SqliteBookingDbContext>(o => o.UseSqlite(connectionString));
                services.AddSingleton<IDbContextFactory<BookingDbContext>, Adapter<SqliteBookingDbContext>>();
                break;
            case "postgres" or "postgresql" or "pgsql":
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException("ConnectionStrings__Default is required for PostgreSQL.");
                }
                services.AddDbContextFactory<PostgresBookingDbContext>(o => o.UseNpgsql(connectionString));
                services.AddSingleton<IDbContextFactory<BookingDbContext>, Adapter<PostgresBookingDbContext>>();
                break;
            default:
                throw new InvalidOperationException($"Unknown Database:Provider '{provider}'. Use sqlite or postgres.");
        }
    }

    private sealed class Adapter<T>(IDbContextFactory<T> inner) : IDbContextFactory<BookingDbContext>
        where T : BookingDbContext
    {
        public BookingDbContext CreateDbContext() => inner.CreateDbContext();
    }
}

/// <summary>Used by "dotnet ef migrations add ... --context SqliteBookingDbContext".</summary>
public sealed class SqliteDesignTimeFactory : IDesignTimeDbContextFactory<SqliteBookingDbContext>
{
    public SqliteBookingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqliteBookingDbContext>().UseSqlite("Data Source=design.db").Options);
}

/// <summary>Used by "dotnet ef migrations add ... --context PostgresBookingDbContext".</summary>
public sealed class PostgresDesignTimeFactory : IDesignTimeDbContextFactory<PostgresBookingDbContext>
{
    public PostgresBookingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresBookingDbContext>().UseNpgsql("Host=localhost;Database=design").Options);
}
