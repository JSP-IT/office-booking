using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Data;

/// <summary>Per-person settings of the app: the user interface language and email confirmations.</summary>
public sealed record ExportPrefs(string? Locale = null, bool? EmailConfirmations = null);

/// <summary>A person of the export document, referred to from the data by <see cref="Ref"/>.</summary>
public sealed record ExportUser(string Ref, string Email, string Name, bool Active, ExportPrefs? Prefs = null);

/// <summary>The organisation's settings (the single settings row).</summary>
public sealed record ExportSettings(string OrganizationName, string TimeZoneId, bool ShowOrganizerNames, int MaxDaysAhead, int RetentionDays);

/// <summary>The opening hours of one weekday, in minutes from local midnight.</summary>
public sealed record ExportOpeningHours(DayOfWeek Day, bool IsOpen, int OpensMinute, int ClosesMinute);

public sealed record ExportEquipment(int Id, string Name);

public sealed record ExportResource(
    int Id,
    string Name,
    ResourceType Type,
    string? Location,
    string? Description,
    int Capacity,
    int? MaxBookingMinutes,
    bool IsActive,
    DateTime CreatedAt,
    List<int> Equipment);

public sealed record ExportSeries(int Id, RecurrenceFrequency Frequency, int Interval, List<DayOfWeek> Weekdays, DateOnly UntilDate, DateTime CreatedAt);

public sealed record ExportBooking(
    int Id,
    Guid Uid,
    int ResourceId,
    string Organizer,
    string Title,
    string? Notes,
    int? Attendees,
    bool IsPrivate,
    DateTime Start,
    DateTime End,
    BookingStatus Status,
    int? SeriesId,
    int Sequence,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? CancelledAt,
    string? CancelledBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportSource? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExportSuiteKey? SuiteKey = null);

/// <summary>The JSP-IT Business Suite app a booking was made from, with the title and address of the item there.</summary>
public sealed record ExportSource(string App, string? Title = null, string? Url = null);

/// <summary>
/// The Idempotency-Key a booking was made with through the booking endpoint, the person who sent it and the
/// fingerprint of that request, so that a repeated request still finds the booking after an import.
/// </summary>
public sealed record ExportSuiteKey(string By, string Key, string Fingerprint);

/// <summary>A period when a resource, or the whole office (no resource), cannot be booked.</summary>
public sealed record ExportPeriod(int Id, int? ResourceId, DateTime Start, DateTime End, string Reason);

/// <summary>The organisation's own content: the <c>data</c> of the export document.</summary>
public sealed record ExportData(
    ExportSettings Settings,
    List<ExportOpeningHours> OpeningHours,
    List<ExportEquipment> Equipment,
    List<ExportResource> Resources,
    List<ExportSeries> Series,
    List<ExportBooking> Bookings,
    List<ExportPeriod> UnavailablePeriods);

/// <summary>The export document of <c>GET /api/suite/export</c> (integration contract 1).</summary>
public sealed record ExportDocument(
    int Contract,
    string App,
    string Format,
    int FormatVersion,
    string AppVersion,
    string ExportedAt,
    List<ExportUser> Users,
    ExportData Data,
    Dictionary<string, int> Counts);

/// <summary>A validated document, ready to be written.</summary>
public sealed record ImportPlan(
    List<ExportUser> Users,
    Settings Settings,
    List<OpeningHours> OpeningHours,
    List<EquipmentItem> Equipment,
    List<(Resource Resource, List<int> Equipment)> Resources,
    List<BookingSeries> Series,
    List<(Booking Booking, string Organizer, string? CancelledBy, string? KeyOwner)> Bookings,
    List<UnavailablePeriod> Periods);

/// <summary>
/// The result of an import: the records per kind and the people matched or created, or, when the app has data of
/// its own, what blocks the import (and nothing was written).
/// </summary>
public sealed record ImportOutcome(Dictionary<string, int> Imported, int UsersMatched, int UsersCreated, Dictionary<string, int> Blocking)
{
    public bool Succeeded => Blocking.Count == 0;
}

/// <summary>A document that cannot be imported, with the reason.</summary>
public sealed class InvalidDocumentException(string detail) : Exception(detail);

/// <summary>
/// Moving the organisation's data from one JSP-IT Business Suite installation to another: the export document of the
/// app's own content (no demo rows, no passwords, security stamps, calendar feed tokens or single sign-on subjects),
/// and its import into an empty app in one transaction. Records keep their ids; people are referred to by a
/// reference in the document and matched by email address on import.
/// </summary>
public static class SuiteExportData
{
    public const string Format = "office-booking-suite-export";
    public const int FormatVersion = 1;

    /// <summary>
    /// The JSON of the document: camelCase names, enum values as camelCase strings, times as UTC ISO 8601, and strict
    /// types on reading.
    /// </summary>
    public static readonly JsonSerializerOptions Json = CreateJsonOptions();

    /// <summary>The app's version without the build metadata, e.g. 0.5.0.</summary>
    public static string AppVersion { get; } =
        (typeof(SuiteExportData).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    /// <summary>
    /// The whole export document of the database. The same data gives the same document apart from <c>exportedAt</c>.
    /// The demo data is left out as if it had been removed (see <see cref="DemoData"/>): a demo resource with real
    /// bookings and a demo user who organises real bookings stay as ordinary records, and other references from real
    /// records to demo records are cleared.
    /// </summary>
    public static async Task<ExportDocument> ExportAsync(BookingDbContext db, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var users = await db.Users.AsNoTracking()
            .Where(u => !u.IsDemo || db.Bookings.Any(b => b.OrganizerId == u.Id && !b.IsDemo))
            .ToListAsync(ct);
        users = [.. users.OrderBy(u => u.Email, StringComparer.Ordinal).ThenBy(u => u.Id)];
        var refs = users.Select((u, i) => (u.Id, Ref: "u" + (i + 1).ToString(CultureInfo.InvariantCulture))).ToDictionary(p => p.Id, p => p.Ref);
        var exportUsers = users
            .Select(u => new ExportUser(refs[u.Id], u.Email.ToLowerInvariant(), u.Name, u.IsActive, new ExportPrefs(u.Locale, u.EmailConfirmations)))
            .ToList();

        var s = await db.Settings.AsNoTracking().SingleOrDefaultAsync(ct) ?? new Settings();
        var settings = new ExportSettings(s.OrganizationName, s.TimeZoneId, s.ShowOrganizerNames, s.MaxDaysAhead, s.RetentionDays);
        var stored = await db.OpeningHours.AsNoTracking().ToDictionaryAsync(h => h.Day, ct);
        var hours = BookingDbContext.DefaultOpeningHours().Select(h => stored.GetValueOrDefault(h.Day) ?? h).OrderBy(h => h.Day)
            .Select(h => new ExportOpeningHours(h.Day, h.IsOpen, h.OpensMinute, h.ClosesMinute)).ToList();

        var equipment = (await db.Equipment.AsNoTracking().Where(e => !e.IsDemo).ToListAsync(ct)).OrderBy(e => e.Id)
            .Select(e => new ExportEquipment(e.Id, e.Name)).ToList();
        var equipmentIds = equipment.Select(e => e.Id).ToHashSet();

        var resources = (await db.Resources.AsNoTracking().Include(r => r.Equipment)
                .Where(r => !r.IsDemo || db.Bookings.Any(b => b.ResourceId == r.Id && !b.IsDemo)
                    || db.UnavailablePeriods.Any(p => p.ResourceId == r.Id && !p.IsDemo))
                .ToListAsync(ct))
            .OrderBy(r => r.Id)
            .Select(r => new ExportResource(r.Id, r.Name, r.Type, r.Location, r.Description, r.Capacity, r.MaxBookingMinutes, r.IsActive, r.CreatedUtc,
                [.. r.Equipment.Select(e => e.Id).Where(equipmentIds.Contains).Order()]))
            .ToList();

        var series = (await db.BookingSeries.AsNoTracking().Where(x => !x.IsDemo).ToListAsync(ct)).OrderBy(x => x.Id)
            .Select(x => new ExportSeries(x.Id, x.Frequency, x.Interval, [.. Week.Where(day => x.Weekdays.Contains(day))], x.UntilDate, x.CreatedUtc))
            .ToList();
        var seriesIds = series.Select(x => x.Id).ToHashSet();

        var bookings = (await db.Bookings.AsNoTracking().Where(b => !b.IsDemo).ToListAsync(ct)).OrderBy(b => b.Id)
            .Select(b => new ExportBooking(b.Id, b.Uid, b.ResourceId, refs[b.OrganizerId], b.Title, b.Notes, b.Attendees, b.IsPrivate, b.StartUtc, b.EndUtc,
                b.Status, b.SeriesId is { } seriesId && seriesIds.Contains(seriesId) ? seriesId : null, b.Sequence, b.CreatedUtc, b.UpdatedUtc,
                b.CancelledUtc, b.CancelledById is { } by && refs.TryGetValue(by, out var byRef) ? byRef : null,
                b.SourceApp is null ? null : new ExportSource(b.SourceApp, b.SourceTitle, b.SourceUrl),
                b.SuiteKey is not null && b.SuiteFingerprint is not null && b.SuiteKeyOwnerId is { } owner && refs.TryGetValue(owner, out var ownerRef)
                    ? new ExportSuiteKey(ownerRef, b.SuiteKey, b.SuiteFingerprint)
                    : null))
            .ToList();

        var periods = (await db.UnavailablePeriods.AsNoTracking().Where(p => !p.IsDemo).ToListAsync(ct)).OrderBy(p => p.Id)
            .Select(p => new ExportPeriod(p.Id, p.ResourceId, p.StartUtc, p.EndUtc, p.Reason)).ToList();

        var data = new ExportData(settings, hours, equipment, resources, series, bookings, periods);
        return new ExportDocument(1, Suite.SuiteSummary.App, Format, FormatVersion, AppVersion,
            now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), exportUsers, data, Counts(data));
    }

    /// <summary>The number of records per main kind, for the suite dashboard.</summary>
    public static Dictionary<string, int> Counts(ExportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new()
        {
            ["resources"] = data.Resources.Count,
            ["equipment"] = data.Equipment.Count,
            ["series"] = data.Series.Count,
            ["bookings"] = data.Bookings.Count,
            ["unavailablePeriods"] = data.UnavailablePeriods.Count,
        };
    }

    /// <summary>
    /// The app's own content per kind, leaving out demo data, settings, opening hours and users; only kinds that have
    /// some. An import needs this to be empty.
    /// </summary>
    public static async Task<Dictionary<string, int>> BlockingAsync(BookingDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var counts = new Dictionary<string, int>
        {
            ["resources"] = await db.Resources.CountAsync(r => !r.IsDemo, ct),
            ["equipment"] = await db.Equipment.CountAsync(e => !e.IsDemo, ct),
            ["series"] = await db.BookingSeries.CountAsync(s => !s.IsDemo, ct),
            ["bookings"] = await db.Bookings.CountAsync(b => !b.IsDemo, ct),
            ["unavailablePeriods"] = await db.UnavailablePeriods.CountAsync(p => !p.IsDemo, ct),
        };
        return counts.Where(c => c.Value > 0).ToDictionary();
    }

    /// <summary>
    /// Checks the users and data of a document as the app's own forms and the database would, and turns them into
    /// records. Throws <see cref="InvalidDocumentException"/> with the first problem; nothing is written.
    /// </summary>
    public static ImportPlan Validate(List<ExportUser> users, ExportData data)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(data);

        var people = new HashSet<string>(StringComparer.Ordinal);
        var emails = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (user, i) in users.Select((u, i) => (u, i)))
        {
            var where = $"users[{i}]";
            Check(!string.IsNullOrWhiteSpace(user.Ref) && user.Ref.Length <= 100, $"{where}: ref must be 1 to 100 characters");
            Check(people.Add(user.Ref), $"{where}: duplicate ref {user.Ref}");
            var email = AccountService.NormalizeEmail(user.Email);
            Check(email.Length is >= 3 and <= 255 && System.Net.Mail.MailAddress.TryCreate(email, out _), $"{where}: email is not valid");
            Check(emails.Add(email), $"{where}: duplicate email {email}");
            Text(user.Name, 100, required: true, $"{where}: name");
            Check(user.Prefs?.Locale is null or "fi" or "en", $"{where}: prefs.locale must be fi or en");
        }

        string Person(string? reference, string where) =>
            reference is not null && people.Contains(reference) ? reference : throw new InvalidDocumentException($"{where}: unknown user ref {reference}");

        var s = data.Settings;
        Check(TimeZoneInfo.TryFindSystemTimeZoneById(s.TimeZoneId, out _), "settings: timeZoneId is not a known time zone");
        Check(s.MaxDaysAhead is >= 1 and <= 730, "settings: maxDaysAhead must be 1 to 730");
        Check(s.RetentionDays is >= 30 and <= 3650, "settings: retentionDays must be 30 to 3650");
        Text(s.OrganizationName, 150, required: false, "settings: organizationName");
        var settings = new Settings
        {
            OrganizationName = s.OrganizationName,
            TimeZoneId = s.TimeZoneId,
            ShowOrganizerNames = s.ShowOrganizerNames,
            MaxDaysAhead = s.MaxDaysAhead,
            RetentionDays = s.RetentionDays,
        };

        Check(data.OpeningHours.Count == 7 && data.OpeningHours.Select(h => h.Day).Distinct().Count() == 7 && data.OpeningHours.All(h => Enum.IsDefined(h.Day)),
            "openingHours: one entry for each of the seven days is needed");
        foreach (var h in data.OpeningHours)
        {
            Check(h.OpensMinute >= 0 && h.ClosesMinute <= 1440 && h.OpensMinute < h.ClosesMinute
                && (!h.IsOpen || (h.OpensMinute % BookingService.GridMinutes == 0 && h.ClosesMinute % BookingService.GridMinutes == 0)),
                $"openingHours: the hours of {h.Day} are not valid");
        }
        var hours = data.OpeningHours.Select(h => new OpeningHours { Day = h.Day, IsOpen = h.IsOpen, OpensMinute = h.OpensMinute, ClosesMinute = h.ClosesMinute })
            .ToList();

        var equipment = new List<EquipmentItem>();
        var equipmentNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (e, i) in data.Equipment.Select((e, i) => (e, i)))
        {
            Text(e.Name, 60, required: true, $"equipment[{i}]: name");
            Check(equipmentNames.Add(e.Name), $"equipment[{i}]: duplicate name {e.Name}");
            equipment.Add(new EquipmentItem { Id = e.Id, Name = e.Name });
        }
        UniqueIds("equipment", equipment.Select(e => e.Id));
        var equipmentIds = equipment.Select(e => e.Id).ToHashSet();

        var resources = new List<(Resource, List<int>)>();
        var resourceNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (r, i) in data.Resources.Select((r, i) => (r, i)))
        {
            var where = $"resources[{i}]";
            Text(r.Name, 100, required: true, $"{where}: name");
            Check(resourceNames.Add(r.Name), $"{where}: duplicate name {r.Name}");
            Check(Enum.IsDefined(r.Type), $"{where}: unknown type");
            Text(r.Location, 150, required: false, $"{where}: location");
            Text(r.Description, 1000, required: false, $"{where}: description");
            Check(r.Capacity is >= 1 and <= 1000, $"{where}: capacity must be 1 to 1000");
            Check(r.MaxBookingMinutes is null or (>= BookingService.GridMinutes and <= 1440) && (r.MaxBookingMinutes ?? 0) % BookingService.GridMinutes == 0,
                $"{where}: maxBookingMinutes is not valid");
            foreach (var id in r.Equipment)
            {
                Check(equipmentIds.Contains(id), $"{where}: unknown equipment {id}");
            }
            Check(r.Equipment.Distinct().Count() == r.Equipment.Count, $"{where}: duplicate equipment");
            resources.Add((new Resource
            {
                Id = r.Id,
                Name = r.Name,
                Type = r.Type,
                Location = r.Location,
                Description = r.Description,
                Capacity = r.Capacity,
                MaxBookingMinutes = r.MaxBookingMinutes,
                IsActive = r.IsActive,
                CreatedUtc = r.CreatedAt,
            }, r.Equipment));
        }
        UniqueIds("resources", resources.Select(r => r.Item1.Id));
        var resourceIds = resources.Select(r => r.Item1.Id).ToHashSet();

        var series = new List<BookingSeries>();
        foreach (var (x, i) in data.Series.Select((x, i) => (x, i)))
        {
            var where = $"series[{i}]";
            Check(Enum.IsDefined(x.Frequency), $"{where}: unknown frequency");
            Check(x.Interval is >= 1 and <= 4, $"{where}: interval must be 1 to 4");
            Check(x.Weekdays.All(Enum.IsDefined) && x.Weekdays.Distinct().Count() == x.Weekdays.Count, $"{where}: weekdays are not valid");
            Check(x.Frequency != RecurrenceFrequency.Weekly || x.Weekdays.Count > 0, $"{where}: a weekly series needs weekdays");
            series.Add(new BookingSeries
            {
                Id = x.Id,
                Frequency = x.Frequency,
                Interval = x.Interval,
                Weekdays = x.Weekdays.Aggregate(WeekdaySet.None, (set, day) => set | day.ToFlag()),
                UntilDate = x.UntilDate,
                CreatedUtc = x.CreatedAt,
            });
        }
        UniqueIds("series", series.Select(x => x.Id));
        var seriesIds = series.Select(x => x.Id).ToHashSet();

        var bookings = new List<(Booking, string, string?, string?)>();
        var uids = new HashSet<Guid>();
        var keys = new HashSet<(string, string)>();
        foreach (var (b, i) in data.Bookings.Select((b, i) => (b, i)))
        {
            var where = $"bookings[{i}]";
            Check(b.Uid != Guid.Empty && uids.Add(b.Uid), $"{where}: uid is missing or not unique");
            Check(resourceIds.Contains(b.ResourceId), $"{where}: unknown resourceId {b.ResourceId}");
            Check(b.SeriesId is null || seriesIds.Contains(b.SeriesId.Value), $"{where}: unknown seriesId {b.SeriesId}");
            Text(b.Title, BookingService.TitleMaxLength, required: true, $"{where}: title");
            Text(b.Notes, BookingService.NotesMaxLength, required: false, $"{where}: notes");
            Check(b.Attendees is null or (>= 1 and <= 1000), $"{where}: attendees must be 1 to 1000");
            Check(b.End > b.Start, $"{where}: end must be after start");
            Check(Enum.IsDefined(b.Status), $"{where}: unknown status");
            Check(b.Sequence >= 0, $"{where}: sequence must not be negative");
            var organizer = Person(b.Organizer, where);
            var cancelledBy = b.CancelledBy is null ? null : Person(b.CancelledBy, where);
            if (b.Source is { } source)
            {
                Check(Suite.SuiteBookings.IsAppId(source.App), $"{where}: source.app must match ^[a-z0-9-]{{1,40}}$");
                Text(source.Title, Suite.SuiteBookings.SourceTitleMaxLength, required: false, $"{where}: source.title");
                Check(source.Url is null || Suite.SuiteBookings.IsWebAddress(source.Url), $"{where}: source.url must be an http or https address of at most 500 characters");
            }
            string? keyOwner = null;
            if (b.SuiteKey is { } key)
            {
                keyOwner = Person(key.By, where);
                Check(Suite.SuiteBookings.IsIdempotencyKey(key.Key), $"{where}: suiteKey.key is not a valid Idempotency-Key");
                Check(key.Fingerprint is { Length: 64 } && key.Fingerprint.All(char.IsAsciiHexDigitLower), $"{where}: suiteKey.fingerprint must be 64 lowercase hex digits");
                Check(keys.Add((key.By, key.Key)), $"{where}: duplicate suiteKey {key.Key}");
            }
            bookings.Add((new Booking
            {
                Id = b.Id,
                Uid = b.Uid,
                ResourceId = b.ResourceId,
                Title = b.Title,
                Notes = b.Notes,
                Attendees = b.Attendees,
                IsPrivate = b.IsPrivate,
                StartUtc = b.Start,
                EndUtc = b.End,
                Status = b.Status,
                SeriesId = b.SeriesId,
                Sequence = b.Sequence,
                CreatedUtc = b.CreatedAt,
                UpdatedUtc = b.UpdatedAt,
                CancelledUtc = b.CancelledAt,
                SourceApp = b.Source?.App,
                SourceTitle = b.Source?.Title,
                SourceUrl = b.Source?.Url,
                SuiteKey = b.SuiteKey?.Key,
                SuiteFingerprint = b.SuiteKey?.Fingerprint,
            }, organizer, cancelledBy, keyOwner));
        }
        UniqueIds("bookings", bookings.Select(b => b.Item1.Id));

        // Two active bookings of a resource never overlap (the database refuses them too).
        foreach (var resource in bookings.Select(b => b.Item1).Where(b => b.Status == BookingStatus.Active).GroupBy(b => b.ResourceId))
        {
            var ordered = resource.OrderBy(b => b.StartUtc).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                Check(ordered[i].StartUtc >= ordered[i - 1].EndUtc, $"bookings: {ordered[i - 1].Id} and {ordered[i].Id} overlap");
            }
        }

        var periods = new List<UnavailablePeriod>();
        foreach (var (p, i) in data.UnavailablePeriods.Select((p, i) => (p, i)))
        {
            var where = $"unavailablePeriods[{i}]";
            Check(p.ResourceId is null || resourceIds.Contains(p.ResourceId.Value), $"{where}: unknown resourceId {p.ResourceId}");
            Check(p.End > p.Start, $"{where}: end must be after start");
            Text(p.Reason, 150, required: true, $"{where}: reason");
            periods.Add(new UnavailablePeriod { Id = p.Id, ResourceId = p.ResourceId, StartUtc = p.Start, EndUtc = p.End, Reason = p.Reason });
        }
        UniqueIds("unavailablePeriods", periods.Select(p => p.Id));

        return new ImportPlan(users, settings, hours, equipment, resources, series, bookings, periods);
    }

    /// <summary>
    /// Writes a validated document into an empty app in one transaction: removes the demo data, replaces the settings
    /// and opening hours, matches or creates the people and adds the records with their ids. When the app has data of
    /// its own, nothing is written and the outcome tells what blocks the import. Sends nothing.
    /// </summary>
    public static async Task<ImportOutcome> ImportAsync(IDbContextFactory<BookingDbContext> dbFactory, ImportPlan plan, string exportId, DateTime now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        ArgumentNullException.ThrowIfNull(plan);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var blocking = await BlockingAsync(db, ct);
        if (blocking.Count > 0)
        {
            return new ImportOutcome(new Dictionary<string, int>(), 0, 0, blocking);
        }
        await DemoData.RemoveAsync(db, ct);

        // People: the local user with the address, or a new one without a password or a single sign-on account, with
        // the lowest role, linked at their first single sign-on.
        var local = await db.Users.ToDictionaryAsync(u => u.Email, StringComparer.Ordinal, ct);
        var users = new Dictionary<string, User>(StringComparer.Ordinal);
        int matched = 0, created = 0;
        foreach (var person in plan.Users)
        {
            var email = AccountService.NormalizeEmail(person.Email);
            if (local.TryGetValue(email, out var user))
            {
                matched++;
            }
            else
            {
                user = new User { Name = person.Name, Email = email, Role = UserRole.Employee, IsActive = person.Active, CreatedUtc = now };
                if (person.Prefs?.Locale is { } locale)
                {
                    user.Locale = locale;
                }
                if (person.Prefs?.EmailConfirmations is { } confirmations)
                {
                    user.EmailConfirmations = confirmations;
                }
                db.Users.Add(user);
                local[email] = user;
                created++;
            }
            users[person.Ref] = user;
        }

        // Shared settings and opening hours are replaced; the last import is remembered.
        var settings = await db.Settings.SingleOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new Settings();
            db.Settings.Add(settings);
        }
        settings.OrganizationName = plan.Settings.OrganizationName;
        settings.TimeZoneId = plan.Settings.TimeZoneId;
        settings.ShowOrganizerNames = plan.Settings.ShowOrganizerNames;
        settings.MaxDaysAhead = plan.Settings.MaxDaysAhead;
        settings.RetentionDays = plan.Settings.RetentionDays;
        settings.LastImportId = exportId;
        var hours = await db.OpeningHours.ToDictionaryAsync(h => h.Day, ct);
        foreach (var h in plan.OpeningHours)
        {
            if (!hours.TryGetValue(h.Day, out var row))
            {
                row = new OpeningHours { Day = h.Day };
                db.OpeningHours.Add(row);
            }
            (row.IsOpen, row.OpensMinute, row.ClosesMinute) = (h.IsOpen, h.OpensMinute, h.ClosesMinute);
        }

        // The records keep their ids.
        db.Equipment.AddRange(plan.Equipment);
        var equipment = plan.Equipment.ToDictionary(e => e.Id);
        foreach (var (resource, items) in plan.Resources)
        {
            resource.Equipment = [.. items.Select(id => equipment[id])];
            db.Resources.Add(resource);
        }
        db.BookingSeries.AddRange(plan.Series);
        await db.SaveChangesAsync(ct);
        foreach (var (booking, organizer, cancelledBy, keyOwner) in plan.Bookings)
        {
            booking.OrganizerId = users[organizer].Id;
            booking.CancelledById = cancelledBy is null ? null : users[cancelledBy].Id;
            booking.SuiteKeyOwnerId = keyOwner is null ? null : users[keyOwner].Id;
            db.Bookings.Add(booking);
        }
        db.UnavailablePeriods.AddRange(plan.Periods);
        await db.SaveChangesAsync(ct);

        // New records continue after the imported ids. SQLite's AUTOINCREMENT does that by itself; PostgreSQL's
        // identity sequences are moved past them.
        if (db.Database.IsNpgsql())
        {
            foreach (var table in new[] { "Users", "Equipment", "Resources", "BookingSeries", "Bookings", "UnavailablePeriods" })
            {
                var sql = "SELECT setval(pg_get_serial_sequence('\"" + table + "\"', 'Id'), COALESCE((SELECT MAX(\"Id\") FROM \"" + table
                    + "\"), 0) + 1, false);";
                await db.Database.ExecuteSqlRawAsync(sql, ct);
            }
        }
        await tx.CommitAsync(ct);

        var imported = new Dictionary<string, int>
        {
            ["resources"] = plan.Resources.Count,
            ["equipment"] = plan.Equipment.Count,
            ["series"] = plan.Series.Count,
            ["bookings"] = plan.Bookings.Count,
            ["unavailablePeriods"] = plan.Periods.Count,
        };
        return new ImportOutcome(imported, matched, created, new Dictionary<string, int>());
    }

    private static void UniqueIds(string kind, IEnumerable<int> ids)
    {
        var seen = new HashSet<int>();
        foreach (var id in ids)
        {
            Check(id > 0, $"{kind}: id {id} is not a positive number");
            Check(seen.Add(id), $"{kind}: duplicate id {id}");
        }
    }

    private static void Text(string? value, int max, bool required, string what)
    {
        Check(!required || !string.IsNullOrWhiteSpace(value), $"{what} is required");
        Check(value is null || value.Length <= max, $"{what} is longer than {max} characters");
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition)
        {
            throw new InvalidDocumentException(detail);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            NumberHandling = JsonNumberHandling.Strict,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new UtcTime());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>A point in time as UTC ISO 8601 ("2027-03-22T06:00:00Z"); on reading, any offset is turned into UTC.</summary>
    private sealed class UtcTime : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && reader.TryGetDateTimeOffset(out var value)
                ? value.UtcDateTime
                : throw new JsonException("A time such as \"2027-03-22T06:00:00Z\" is expected.");

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(DateTime.SpecifyKind(value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value, DateTimeKind.Utc));
    }
}
