namespace OfficeBooking.Domain;

/// <summary>Opening hours of one weekday, in minutes from local midnight. Closes may be 1440 (midnight).</summary>
public sealed class OpeningHours
{
    public DayOfWeek Day { get; set; }

    public bool IsOpen { get; set; }

    public int OpensMinute { get; set; }

    public int ClosesMinute { get; set; }
}

/// <summary>
/// A period when a resource cannot be booked (maintenance, renovation), or when the whole office is closed
/// (ResourceId null), for example a public holiday.
/// </summary>
public sealed class UnavailablePeriod
{
    public int Id { get; set; }

    public int? ResourceId { get; set; }

    public Resource? Resource { get; set; }

    public DateTime StartUtc { get; set; }

    public DateTime EndUtc { get; set; }

    public required string Reason { get; set; }

    /// <summary>Added by the JSP-IT Business Suite demo data, which removes it again.</summary>
    public bool IsDemo { get; set; }
}

/// <summary>Organisation-wide settings, stored as a single row.</summary>
public sealed class Settings
{
    public int Id { get; set; } = 1;

    public string OrganizationName { get; set; } = "";

    /// <summary>IANA time zone of the office, for example Europe/Helsinki. All local times use it.</summary>
    public string TimeZoneId { get; set; } = "Europe/Helsinki";

    /// <summary>Whether employees see who booked a resource. Administrators always see it.</summary>
    public bool ShowOrganizerNames { get; set; } = true;

    /// <summary>How many days ahead bookings can be made.</summary>
    public int MaxDaysAhead { get; set; } = 180;

    /// <summary>How many days cancelled and past bookings are kept before they are deleted.</summary>
    public int RetentionDays { get; set; } = 365;

    /// <summary>The export id of the last import from another JSP-IT Business Suite installation, or null.</summary>
    public string? LastImportId { get; set; }
}
