namespace OfficeBooking.Domain;

public enum BookingStatus
{
    Active = 0,
    Cancelled = 1,
}

/// <summary>A reservation of one resource for a time range. Times are UTC instants; the end is exclusive.</summary>
public sealed class Booking
{
    public int Id { get; set; }

    public int ResourceId { get; set; }

    public Resource Resource { get; set; } = null!;

    public int OrganizerId { get; set; }

    public User Organizer { get; set; } = null!;

    public required string Title { get; set; }

    public string? Notes { get; set; }

    /// <summary>Expected number of people, or null if not given.</summary>
    public int? Attendees { get; set; }

    /// <summary>When true, other employees see only that the resource is booked, not the title or notes.</summary>
    public bool IsPrivate { get; set; }

    public DateTime StartUtc { get; set; }

    public DateTime EndUtc { get; set; }

    public BookingStatus Status { get; set; } = BookingStatus.Active;

    public int? SeriesId { get; set; }

    public BookingSeries? Series { get; set; }

    /// <summary>Stable identifier for calendar programs (iCalendar UID).</summary>
    public Guid Uid { get; set; } = Guid.NewGuid();

    /// <summary>Revision number for calendar programs (iCalendar SEQUENCE); increases on every change.</summary>
    public int Sequence { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? CancelledUtc { get; set; }

    public int? CancelledById { get; set; }

    public User? CancelledBy { get; set; }

    /// <summary>Added by the JSP-IT Business Suite demo data, which removes it again.</summary>
    public bool IsDemo { get; set; }

    /// <summary>The JSP-IT Business Suite app the booking was made from (POST /api/suite/bookings), or null.</summary>
    public string? SourceApp { get; set; }

    /// <summary>The title of the item in that app, for example a meeting, or null.</summary>
    public string? SourceTitle { get; set; }

    /// <summary>The address of the item in that app (http or https), or null.</summary>
    public string? SourceUrl { get; set; }

    /// <summary>The caller's Idempotency-Key of POST /api/suite/bookings, unique per person (<see cref="SuiteKeyOwnerId"/>).</summary>
    public string? SuiteKey { get; set; }

    /// <summary>The person who made the booking with <see cref="SuiteKey"/>.</summary>
    public int? SuiteKeyOwnerId { get; set; }

    /// <summary>SHA-256 (hex) of the request that came with <see cref="SuiteKey"/>, to refuse the key with another request.</summary>
    public string? SuiteFingerprint { get; set; }

    public bool IsActive => Status == BookingStatus.Active;

    public TimeSpan Duration => EndUtc - StartUtc;
}

public enum RecurrenceFrequency
{
    /// <summary>Every day the office is open.</summary>
    Daily = 0,

    /// <summary>On selected weekdays every N weeks.</summary>
    Weekly = 1,
}

/// <summary>The rule a recurring booking was created from. Its occurrences are ordinary bookings with SeriesId set.</summary>
public sealed class BookingSeries
{
    public int Id { get; set; }

    public RecurrenceFrequency Frequency { get; set; }

    /// <summary>Every N weeks (weekly) or every N days (daily).</summary>
    public int Interval { get; set; } = 1;

    /// <summary>Selected weekdays for weekly recurrence.</summary>
    public WeekdaySet Weekdays { get; set; }

    /// <summary>Last local date of the series (inclusive).</summary>
    public DateOnly UntilDate { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Added by the JSP-IT Business Suite demo data, which removes it again.</summary>
    public bool IsDemo { get; set; }

    public List<Booking> Bookings { get; set; } = [];
}

[Flags]
public enum WeekdaySet
{
    None = 0,
    Monday = 1,
    Tuesday = 2,
    Wednesday = 4,
    Thursday = 8,
    Friday = 16,
    Saturday = 32,
    Sunday = 64,
    WorkingDays = Monday | Tuesday | Wednesday | Thursday | Friday,
}

public static class WeekdaySetExtensions
{
    public static WeekdaySet ToFlag(this DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => WeekdaySet.Monday,
        DayOfWeek.Tuesday => WeekdaySet.Tuesday,
        DayOfWeek.Wednesday => WeekdaySet.Wednesday,
        DayOfWeek.Thursday => WeekdaySet.Thursday,
        DayOfWeek.Friday => WeekdaySet.Friday,
        DayOfWeek.Saturday => WeekdaySet.Saturday,
        _ => WeekdaySet.Sunday,
    };

    public static bool Contains(this WeekdaySet set, DayOfWeek day) => (set & day.ToFlag()) != 0;
}
