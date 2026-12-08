namespace OfficeBooking.Domain;

public enum ResourceType
{
    MeetingRoom = 0,
    Workstation = 1,
    SharedResource = 2,
}

public sealed class Resource
{
    public int Id { get; set; }

    public required string Name { get; set; }

    public ResourceType Type { get; set; }

    /// <summary>Where the resource is, for example "2nd floor, east wing".</summary>
    public string? Location { get; set; }

    public string? Description { get; set; }

    /// <summary>Number of people the resource is meant for (1 for a workstation or most shared resources).</summary>
    public int Capacity { get; set; } = 1;

    /// <summary>Longest allowed booking in minutes, or null for no limit other than the opening hours.</summary>
    public int? MaxBookingMinutes { get; set; }

    public bool IsActive { get; set; } = true;

    public List<EquipmentItem> Equipment { get; set; } = [];

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Added by the JSP-IT Business Suite demo data, which removes it again.</summary>
    public bool IsDemo { get; set; }
}

/// <summary>Equipment that a resource can have, for example a projector or a height-adjustable desk.</summary>
public sealed class EquipmentItem
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Added by the JSP-IT Business Suite demo data, which removes it again.</summary>
    public bool IsDemo { get; set; }

    public List<Resource> Resources { get; set; } = [];
}
