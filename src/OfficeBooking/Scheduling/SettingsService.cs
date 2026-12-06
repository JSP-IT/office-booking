using Microsoft.EntityFrameworkCore;
using OfficeBooking.Data;
using OfficeBooking.Domain;

namespace OfficeBooking.Scheduling;

/// <summary>Cached organisation settings and opening hours. Reloaded whenever an administrator saves them.</summary>
public sealed class SettingsService(IDbContextFactory<BookingDbContext> dbFactory, TimeProvider time)
{
    private readonly Lock gate = new();
    private Snapshot? current;

    public sealed record Snapshot(Settings Settings, IReadOnlyDictionary<DayOfWeek, OpeningHours> Hours, OfficeClock Clock)
    {
        public OpeningHours HoursOn(DateOnly date) => Hours[date.DayOfWeek];

        /// <summary>Earliest opening and latest closing minute over the week, for calendar views.</summary>
        public (int Opens, int Closes) WeekSpan()
        {
            var open = Hours.Values.Where(h => h.IsOpen).ToList();
            return open.Count == 0 ? (8 * 60, 17 * 60) : (open.Min(h => h.OpensMinute), open.Max(h => h.ClosesMinute));
        }
    }

    public Snapshot Current
    {
        get
        {
            lock (gate)
            {
                return current ??= Load();
            }
        }
    }

    public OfficeClock Clock => Current.Clock;

    public void Reload()
    {
        lock (gate)
        {
            current = Load();
        }
    }

    private Snapshot Load()
    {
        using var db = dbFactory.CreateDbContext();
        var settings = db.Settings.AsNoTracking().SingleOrDefault() ?? new Settings();
        var hours = db.OpeningHours.AsNoTracking().ToList();
        var byDay = BookingDbContext.DefaultOpeningHours().ToDictionary(h => h.Day);
        foreach (var h in hours)
        {
            byDay[h.Day] = h;
        }
        return new Snapshot(settings, byDay, new OfficeClock(OfficeClock.FindZone(settings.TimeZoneId), time));
    }
}
