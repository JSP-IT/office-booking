namespace OfficeBooking.Domain;

public enum UserRole
{
    Employee = 0,
    Admin = 1,
}

public sealed class User
{
    public int Id { get; set; }

    public required string Name { get; set; }

    /// <summary>Stored in lower case; unique.</summary>
    public required string Email { get; set; }

    /// <summary>Empty for users who sign in only through single sign-on.</summary>
    public string PasswordHash { get; set; } = "";

    /// <summary>The subject ("sub") of the linked single sign-on account, or null; unique.</summary>
    public string? OidcSubject { get; set; }

    public UserRole Role { get; set; } = UserRole.Employee;

    /// <summary>User interface language: "fi" or "en".</summary>
    public string Locale { get; set; } = "fi";

    public bool IsActive { get; set; } = true;

    /// <summary>Receive booking confirmations by email (when email is configured).</summary>
    public bool EmailConfirmations { get; set; } = true;

    /// <summary>Changes when the password changes or the account is deactivated, which ends existing sessions.</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>Secret part of the personal calendar feed address, or null when the feed is off.</summary>
    public string? CalendarFeedToken { get; set; }

    public int FailedLogins { get; set; }

    public DateTime? LockedUntilUtc { get; set; }

    public DateTime? LastLoginUtc { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// A fictitious person of the JSP-IT Business Suite demo data, which removes it again. Demo users cannot sign in: they
    /// have no password, are inactive and are never linked to a single sign-on account.
    /// </summary>
    public bool IsDemo { get; set; }

    public bool IsAdmin => Role == UserRole.Admin;

    public bool HasPassword => PasswordHash.Length > 0;
}
