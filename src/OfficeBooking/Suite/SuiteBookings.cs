using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Suite;

/// <summary>A resource of a booking in the answers of the booking endpoints.</summary>
public sealed record SuiteResourceRef(string Id, string Name, string Type, string? Location);

/// <summary>A booking in the answers of the booking endpoints.</summary>
public sealed record SuiteBooking(string Id, int Version, string Status, string Title, string Start, string End, SuiteResourceRef Resource, string Url);

/// <summary>The answer of <c>POST</c>, <c>GET</c>, <c>PUT</c> and <c>DELETE /api/suite/bookings</c>.</summary>
public sealed record SuiteBookingResponse(int Contract, string App, SuiteBooking Booking);

/// <summary>A resource and whether it can be booked for the time asked for; <c>reason</c> and <c>message</c> say why not.</summary>
public sealed record SuiteAvailableResource(string Id, string Name, string Type, string? Location, int Capacity, bool Available, string? Reason,
    string? Message);

/// <summary>The answer of <c>GET /api/suite/bookings/availability</c>.</summary>
public sealed record SuiteAvailabilityResponse(int Contract, string App, string? Start, string? End, IReadOnlyList<SuiteAvailableResource> Resources);

/// <summary>An error of the booking endpoints: a stable code, a translated message and, for 409, the reason.</summary>
public sealed record SuiteBookingError(
    string Error,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null);

/// <summary>
/// The booking endpoints of JSP-IT Business Suite (integration contract 1): other apps, such as Meeting Minutes and
/// Employee Onboarding, see which resources are free and book one for the signed-in person with that person's own
/// access token. A booking made here is the person's own booking, made by <see cref="BookingService"/> with every rule
/// of the app's own pages; it keeps where it came from and the caller's Idempotency-Key.
/// </summary>
public static partial class SuiteBookings
{
    public const string Path = "/api/suite/bookings";
    public const int MaxResources = 200;
    public const int SourceTitleMaxLength = 200;
    public const int SourceUrlMaxLength = 500;

    /// <summary>The largest request body: a booking is a few hundred bytes.</summary>
    public const long MaxBodyBytes = 64 * 1024;

    // \z rather than $, which would also accept a trailing line feed.
    [GeneratedRegex(@"^[A-Za-z0-9_.:-]{1,80}\z")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z")]
    private static partial Regex AppPattern();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(Z|z|[+-][0-9]{2}:[0-9]{2})\z")]
    private static partial Regex Rfc3339Pattern();

    [GeneratedRegex(@"^[1-9][0-9]{0,8}\z")]
    private static partial Regex IdPattern();

    public static void MapSuiteBookings(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path + "/availability", async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, BookingService bookings, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            var query = http.Request.Query;
            ResourceType? type = null;
            if (query.TryGetValue("type", out var typeText))
            {
                type = ParseType(typeText.ToString());
                if (type is null)
                {
                    return Invalid(language, "type must be room, desk or shared.");
                }
            }
            int? attendees = null;
            if (query.TryGetValue("attendees", out var attendeesText))
            {
                if (!int.TryParse(attendeesText.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var people) || people is < 1 or > 1000)
                {
                    return Invalid(language, "attendees must be a whole number from 1 to 1000.");
                }
                attendees = people;
            }
            var snapshot = settings.Current;
            var time = ReadTime(Query(query, "start"), Query(query, "end"), Query(query, "date"), snapshot);
            if (time.Invalid is { } invalid)
            {
                return Invalid(language, invalid);
            }

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var resources = await db.Resources.AsNoTracking().Where(r => r.IsActive && (type == null || r.Type == type)).ToListAsync(ct);
            var culture = Text.Culture(language);
            var listed = resources.OrderBy(r => r.Type).ThenBy(r => r.Name, StringComparer.Create(culture, ignoreCase: true)).ThenBy(r => r.Id)
                .Take(MaxResources).ToList();

            var answer = new List<SuiteAvailableResource>(listed.Count);
            foreach (var resource in listed)
            {
                var (problem, detail) = time.Problem != BookingProblem.None
                    ? (time.Problem, (string?)null)
                    : await CheckAsync(bookings, resource.Id, time.Slot!.Value, attendees, ct);
                answer.Add(new SuiteAvailableResource(Id(resource.Id), resource.Name, TypeName(resource.Type), resource.Location, resource.Capacity,
                    problem == BookingProblem.None, problem == BookingProblem.None ? null : Reason(problem),
                    problem == BookingProblem.None ? null : Message(language, problem, detail)));
            }

            string? start = null, end = null;
            if (time.Slot is { } slot)
            {
                (start, end) = Times(slot, snapshot.Clock);
            }
            return Results.Json(new SuiteAvailabilityResponse(1, SuiteSummary.App, start, end, answer));
        }).AllowAnonymous();

        app.MapPost(Path, async (HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, BookingService bookings, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            var actor = new Actor(user.Id, user.IsAdmin);

            IdempotencyKey? idempotency = null;
            var (body, bodyError) = await ReadBodyAsync(http, language, ct);
            if (body is null)
            {
                return bodyError;
            }
            if (http.Request.Headers.TryGetValue("Idempotency-Key", out var keyHeader))
            {
                var key = keyHeader.ToString();
                if (keyHeader.Count != 1 || !KeyPattern().IsMatch(key))
                {
                    return Invalid(language, "Idempotency-Key must match ^[A-Za-z0-9_.:-]{1,80}$.");
                }
                idempotency = new IdempotencyKey(key, Fingerprint("POST", Path, body));
                var earlier = await EarlierAsync(dbFactory, user.Id, key, ct);
                if (earlier is not null)
                {
                    return Replay(http, earlier, idempotency, language, settings.Clock, suite.PublicUrl);
                }
            }

            var (input, inputError) = ReadInput(body, language);
            if (input is null)
            {
                return inputError;
            }
            var snapshot = settings.Current;
            var time = ReadTime(input.Start, input.End, input.Date, snapshot);
            if (time.Invalid is { } invalid)
            {
                return Invalid(language, invalid);
            }
            if (time.Problem != BookingProblem.None)
            {
                return NotBookable(language, time.Problem, null);
            }

            Booking booking;
            try
            {
                booking = await bookings.CreateAsync(actor, input.ToRequest(time.Slot!.Value) with { Idempotency = idempotency }, ct);
            }
            catch (BookingException e)
            {
                return Refused(language, e);
            }
            catch (DbUpdateException) when (idempotency is not null)
            {
                // The same key from the same person at the same time: the other request made the booking.
                var earlier = await EarlierAsync(dbFactory, user.Id, idempotency.Key, ct);
                if (earlier is null)
                {
                    throw;
                }
                return Replay(http, earlier, idempotency, language, settings.Clock, suite.PublicUrl);
            }

            var saved = (await LoadAsync(dbFactory, booking.Id, ct))!;
            http.Response.Headers.Location = $"{Path}/{Id(saved.Id)}";
            return Answer(http, saved, settings.Clock, suite.PublicUrl, StatusCodes.Status201Created);
        }).AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));

        app.MapGet(Path + "/{id}", async (string id, HttpContext http, SuiteSettings suite, AccountService accounts,
            SettingsService settings, CalendarService calendar, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            var booking = await VisibleAsync(calendar, user, id, ct);
            return booking is null ? NotFound(language) : Answer(http, booking, settings.Clock, suite.PublicUrl, StatusCodes.Status200OK);
        }).AllowAnonymous();

        app.MapPut(Path + "/{id}", async (string id, HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, BookingService bookings, CalendarService calendar, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            var booking = await VisibleAsync(calendar, user, id, ct);
            if (booking is null)
            {
                return NotFound(language);
            }
            if (!TryIfMatch(http, out var expected))
            {
                return Invalid(language, "If-Match must be a version such as \"3\".");
            }
            var (body, bodyError) = await ReadBodyAsync(http, language, ct);
            if (body is null)
            {
                return bodyError;
            }
            var (input, inputError) = ReadInput(body, language);
            if (input is null)
            {
                return inputError;
            }
            if (expected is { } version && version != booking.Sequence + 1)
            {
                return VersionMismatch(language);
            }
            if (!booking.IsActive)
            {
                return NotBookable("cancelled", Text.Get(language, "suite.api.cancelled"));
            }
            var time = ReadTime(input.Start, input.End, input.Date, settings.Current);
            if (time.Invalid is { } invalid)
            {
                return Invalid(language, invalid);
            }
            if (time.Problem != BookingProblem.None)
            {
                return NotBookable(language, time.Problem, null);
            }

            try
            {
                await bookings.UpdateAsync(new Actor(user.Id, user.IsAdmin), booking.Id,
                    input.ToRequest(time.Slot!.Value) with { ExpectedSequence = expected is null ? null : expected - 1 }, ct);
            }
            catch (BookingException e)
            {
                return Refused(language, e);
            }
            return Answer(http, (await LoadAsync(dbFactory, booking.Id, ct))!, settings.Clock, suite.PublicUrl, StatusCodes.Status200OK);
        }).AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes));

        app.MapDelete(Path + "/{id}", async (string id, HttpContext http, SuiteSettings suite, AccountService accounts, IDbContextFactory<BookingDbContext> dbFactory,
            SettingsService settings, BookingService bookings, CalendarService calendar, IConfiguration configuration, CancellationToken ct) =>
        {
            var (user, language, error) = await SuiteSummary.AuthorizeAsync(http, suite, accounts, configuration, ct);
            if (user is null)
            {
                return error;
            }
            var booking = await VisibleAsync(calendar, user, id, ct);
            if (booking is null)
            {
                return NotFound(language);
            }
            if (!TryIfMatch(http, out var expected))
            {
                return Invalid(language, "If-Match must be a version such as \"3\".");
            }
            if (expected is { } version && version != booking.Sequence + 1)
            {
                return VersionMismatch(language);
            }
            if (booking.IsActive)
            {
                try
                {
                    await bookings.CancelAsync(new Actor(user.Id, user.IsAdmin), booking.Id, CancelScope.This, expected is null ? null : expected - 1, ct);
                }
                catch (BookingException e)
                {
                    return Refused(language, e);
                }
            }
            return Answer(http, (await LoadAsync(dbFactory, booking.Id, ct))!, settings.Clock, suite.PublicUrl, StatusCodes.Status200OK);
        }).AllowAnonymous();
    }

    /// <summary>A booking as the request gave it, before the time is resolved.</summary>
    internal sealed record BookingInput(int ResourceId, string? Start, string? End, string? Date, string Title, string? Notes, int? Attendees, bool IsPrivate,
        BookingSource? Source)
    {
        public BookingRequest ToRequest(Slot slot) => new()
        {
            ResourceId = ResourceId,
            Date = slot.Date,
            StartMinute = slot.StartMinute,
            EndMinute = slot.EndMinute,
            Title = Title,
            Notes = Notes,
            Attendees = Attendees,
            IsPrivate = IsPrivate,
            Source = Source,
        };
    }

    /// <summary>A local date and the start and end minutes of that date, as the app's own forms give them.</summary>
    internal readonly record struct Slot(DateOnly Date, int StartMinute, int EndMinute);

    /// <summary>
    /// The time of a request: the slot; or a problem of the time itself (the office closed, a time off the 15-minute
    /// steps), which every resource shares; or why the parameters are not valid.
    /// </summary>
    internal sealed record TimeOfRequest(Slot? Slot, BookingProblem Problem, string? Invalid);

    /// <summary>
    /// Reads either <c>start</c> and <c>end</c> (RFC 3339 times with an offset, on one day in the organisation's time
    /// zone) or <c>date</c> (the opening hours of that day).
    /// </summary>
    internal static TimeOfRequest ReadTime(string? start, string? end, string? date, SettingsService.Snapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var clock = snapshot.Clock;
        if (date is not null)
        {
            if (start is not null || end is not null)
            {
                return new(null, BookingProblem.None, "Give either start and end, or date, not both.");
            }
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return new(null, BookingProblem.None, "date must be a date in the form YYYY-MM-DD.");
            }
            var hours = snapshot.HoursOn(day);
            return hours.IsOpen
                ? new(new Slot(day, hours.OpensMinute, hours.ClosesMinute), BookingProblem.None, null)
                : new(null, BookingProblem.Closed, null);
        }
        if (start is null || end is null)
        {
            return new(null, BookingProblem.None, "Give start and end, or date.");
        }
        if (!TryParseInstant(start, out var startAt) || !TryParseInstant(end, out var endAt))
        {
            return new(null, BookingProblem.None, "start and end must be RFC 3339 times with an offset, such as 2026-12-15T10:00:00+02:00.");
        }
        if (endAt <= startAt)
        {
            return new(null, BookingProblem.None, "end must be after start.");
        }

        var startLocal = clock.ToLocal(startAt.UtcDateTime);
        var endLocal = clock.ToLocal(endAt.UtcDateTime);
        var day0 = DateOnly.FromDateTime(startLocal);
        var startMinute = (startLocal.Hour * 60) + startLocal.Minute;
        int endMinute;
        if (DateOnly.FromDateTime(endLocal) == day0)
        {
            endMinute = (endLocal.Hour * 60) + endLocal.Minute;
        }
        else if (DateOnly.FromDateTime(endLocal) == day0.AddDays(1) && endLocal.TimeOfDay == TimeSpan.Zero)
        {
            endMinute = 1440;
        }
        else
        {
            return new(null, BookingProblem.None, "start and end must be on the same day in the time zone of Office Booking.");
        }
        if (startLocal.TimeOfDay.Ticks % TimeSpan.TicksPerMinute != 0 || endLocal.TimeOfDay.Ticks % TimeSpan.TicksPerMinute != 0)
        {
            return new(new Slot(day0, startMinute, endMinute), BookingProblem.NotOnGrid, null);
        }
        // The second occurrence of an hour that repeats when the clocks go back cannot be booked: local times mean the
        // first one.
        if (clock.ToUtc(day0, startMinute) != startAt.UtcDateTime || clock.ToUtc(day0, endMinute) != endAt.UtcDateTime)
        {
            return new(new Slot(day0, startMinute, endMinute), BookingProblem.NonexistentTime, null);
        }
        return new(new Slot(day0, startMinute, endMinute), BookingProblem.None, null);
    }

    private static bool TryParseInstant(string text, out DateTimeOffset value)
    {
        value = default;
        return Rfc3339Pattern().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    /// <summary>A query parameter; a <c>+</c> of an offset that arrived as a space (not URL-encoded) is restored.</summary>
    private static string? Query(IQueryCollection query, string name)
    {
        if (!query.TryGetValue(name, out var value))
        {
            return null;
        }
        var text = value.ToString();
        return text.Length > 6 && text[^6] == ' ' ? string.Concat(text.AsSpan(0, text.Length - 6), "+", text.AsSpan(text.Length - 5)) : text;
    }

    /// <summary>Reads the body of a POST or PUT (a JSON object), or the error answer.</summary>
    private static async Task<(byte[]? Body, IResult Error)> ReadBodyAsync(HttpContext http, string language, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        try
        {
            await http.Request.Body.CopyToAsync(buffer, ct);
        }
        catch (BadHttpRequestException e)
        {
            return (null, Results.Json(new SuiteBookingError(e.StatusCode == StatusCodes.Status413PayloadTooLarge ? "too_large" : "invalid_json",
                Text.Get(language, "suite.api.invalid")), statusCode: e.StatusCode));
        }
        if (buffer.Length > MaxBodyBytes)
        {
            return (null, Results.Json(new SuiteBookingError("too_large", Text.Get(language, "suite.api.invalid")),
                statusCode: StatusCodes.Status413PayloadTooLarge));
        }
        return (buffer.ToArray(), Results.Empty);
    }

    /// <summary>Checks the fields of a booking request. Unknown fields are ignored.</summary>
    internal static (BookingInput? Input, IResult Error) ReadInput(byte[] body, string language)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return (null, Results.Json(new SuiteBookingError("invalid_json", Text.Get(language, "suite.api.invalid"), Detail: "The body is not valid JSON."),
                statusCode: StatusCodes.Status400BadRequest));
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, Invalid(language, "The body must be a JSON object."));
            }
            if (!root.TryGetProperty("resource", out var resourceElement) || resourceElement.ValueKind != JsonValueKind.String
                || !IdPattern().IsMatch(resourceElement.GetString()!) || !int.TryParse(resourceElement.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var resourceId))
            {
                return (null, Invalid(language, "resource must be the id of a resource, such as \"3\"."));
            }
            if (!OptionalString(root, "start", out var start) || !OptionalString(root, "end", out var end) || !OptionalString(root, "date", out var date))
            {
                return (null, Invalid(language, "start, end and date must be strings."));
            }
            if (!OptionalString(root, "title", out var title) || string.IsNullOrWhiteSpace(title) || title.Trim().Length > BookingService.TitleMaxLength)
            {
                return (null, Invalid(language, $"title must be 1 to {BookingService.TitleMaxLength} characters."));
            }
            if (!OptionalString(root, "notes", out var notes) || notes?.Trim().Length > BookingService.NotesMaxLength)
            {
                return (null, Invalid(language, $"notes must be at most {BookingService.NotesMaxLength} characters."));
            }
            int? attendees = null;
            if (root.TryGetProperty("attendees", out var attendeesElement) && attendeesElement.ValueKind != JsonValueKind.Null)
            {
                if (attendeesElement.ValueKind != JsonValueKind.Number || !attendeesElement.TryGetInt32(out var people) || people is < 1 or > 1000)
                {
                    return (null, Invalid(language, "attendees must be null or a whole number from 1 to 1000."));
                }
                attendees = people;
            }
            var isPrivate = false;
            if (root.TryGetProperty("private", out var privateElement) && privateElement.ValueKind != JsonValueKind.Null)
            {
                if (privateElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return (null, Invalid(language, "private must be true or false."));
                }
                isPrivate = privateElement.GetBoolean();
            }
            BookingSource? source = null;
            if (root.TryGetProperty("source", out var sourceElement) && sourceElement.ValueKind != JsonValueKind.Null)
            {
                source = ReadSource(sourceElement);
                if (source is null)
                {
                    return (null, Invalid(language, "source must have app (^[a-z0-9-]{1,40}$), a title of at most 200 characters and an http or https url of at most 500 characters."));
                }
            }
            return (new BookingInput(resourceId, start, end, date, title.Trim(), notes, attendees, isPrivate, source), Results.Empty);
        }
    }

    private static BookingSource? ReadSource(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.String || !IsAppId(app.GetString())
            || !OptionalString(element, "title", out var title) || !OptionalString(element, "url", out var url))
        {
            return null;
        }
        title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        if (title?.Length > SourceTitleMaxLength || (url is not null && !IsWebAddress(url)))
        {
            return null;
        }
        return new BookingSource(app.GetString()!, title, url);
    }

    /// <summary>The id of a JSP-IT Business Suite app, such as <c>meeting-minutes</c>.</summary>
    public static bool IsAppId(string? app) => app is not null && AppPattern().IsMatch(app);

    /// <summary>An Idempotency-Key the endpoint accepts.</summary>
    public static bool IsIdempotencyKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>An absolute http or https address of at most 500 characters.</summary>
    public static bool IsWebAddress(string? url) =>
        url is { Length: > 0 and <= SourceUrlMaxLength } && !url.Any(char.IsWhiteSpace)
        && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>A string field, or a missing or null one (null). False when it has another type.</summary>
    private static bool OptionalString(JsonElement element, string name, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(name, out var field) || field.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (field.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        value = field.GetString();
        return true;
    }

    /// <summary>The If-Match header: absent or <c>*</c> (no check), or a version such as <c>"3"</c>. False when not valid.</summary>
    private static bool TryIfMatch(HttpContext http, out int? version)
    {
        version = null;
        if (!http.Request.Headers.TryGetValue("If-Match", out var header))
        {
            return true;
        }
        var text = header.ToString().Trim();
        if (text == "*")
        {
            return true;
        }
        if (text.StartsWith("W/", StringComparison.Ordinal))
        {
            text = text[2..];
        }
        if (text.Length >= 3 && text[0] == '"' && text[^1] == '"'
            && int.TryParse(text.AsSpan(1, text.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1)
        {
            version = number;
            return true;
        }
        return false;
    }

    /// <summary>SHA-256 (hex) of the method, the path and the exact body.</summary>
    internal static string Fingerprint(string method, string path, byte[] body)
    {
        var head = Encoding.UTF8.GetBytes($"{method} {path}\n");
        return Convert.ToHexStringLower(SHA256.HashData(head.Concat(body).ToArray()));
    }

    private static async Task<Booking?> EarlierAsync(IDbContextFactory<BookingDbContext> dbFactory, int userId, string key, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Bookings.AsNoTracking().Include(b => b.Resource).SingleOrDefaultAsync(b => b.SuiteKeyOwnerId == userId && b.SuiteKey == key, ct);
    }

    private static IResult Replay(HttpContext http, Booking earlier, IdempotencyKey idempotency, string language, OfficeClock clock, string publicUrl)
    {
        if (!string.Equals(earlier.SuiteFingerprint, idempotency.Fingerprint, StringComparison.Ordinal))
        {
            return Results.Json(new SuiteBookingError("idempotency_key_reused", Text.Get(language, "suite.api.key_reused")),
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }
        http.Response.Headers["Idempotent-Replayed"] = "true";
        return Answer(http, earlier, clock, publicUrl, StatusCodes.Status200OK);
    }

    private static async Task<Booking?> LoadAsync(IDbContextFactory<BookingDbContext> dbFactory, int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Bookings.AsNoTracking().Include(b => b.Resource).SingleOrDefaultAsync(b => b.Id == id, ct);
    }

    /// <summary>The person's own booking, or any booking for an administrator, as on the booking's page; else null.</summary>
    private static async Task<Booking?> VisibleAsync(CalendarService calendar, User user, string id, CancellationToken ct) =>
        IdPattern().IsMatch(id) && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? await calendar.BookingAsync(new Actor(user.Id, user.IsAdmin), number, ct)
            : null;

    private static async Task<(BookingProblem Problem, string? Detail)> CheckAsync(BookingService bookings, int resourceId, Slot slot, int? attendees,
        CancellationToken ct)
    {
        var check = await bookings.CheckAsync(new BookingRequest
        {
            ResourceId = resourceId,
            Date = slot.Date,
            StartMinute = slot.StartMinute,
            EndMinute = slot.EndMinute,
            Attendees = attendees,
        }, ct: ct);
        return (check.Problem, check.Detail);
    }

    private static IResult Answer(HttpContext http, Booking booking, OfficeClock clock, string publicUrl, int status)
    {
        var version = booking.Sequence + 1;
        http.Response.Headers.ETag = $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";
        return Results.Json(new SuiteBookingResponse(1, SuiteSummary.App, ToSuite(booking, clock, publicUrl)), statusCode: status);
    }

    public static SuiteBooking ToSuite(Booking booking, OfficeClock clock, string publicUrl)
    {
        ArgumentNullException.ThrowIfNull(booking);
        ArgumentNullException.ThrowIfNull(clock);
        return new SuiteBooking(Id(booking.Id), booking.Sequence + 1, booking.IsActive ? "active" : "cancelled", booking.Title,
            SuiteFeed.Rfc3339(booking.StartUtc, clock.Zone), SuiteFeed.Rfc3339(booking.EndUtc, clock.Zone),
            new SuiteResourceRef(Id(booking.ResourceId), booking.Resource.Name, TypeName(booking.Resource.Type), booking.Resource.Location),
            SuiteFeed.BookingUrl(publicUrl, booking));
    }

    private static (string Start, string End) Times(Slot slot, OfficeClock clock) =>
        (SuiteFeed.Rfc3339(clock.ToUtc(slot.Date, slot.StartMinute, GapHandling.ShiftForward)!.Value, clock.Zone),
            SuiteFeed.Rfc3339(clock.ToUtc(slot.Date, slot.EndMinute, GapHandling.ShiftForward)!.Value, clock.Zone));

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    /// <summary>The product name of a JSP-IT Business Suite app, or its id for an app this version does not know.</summary>
    public static string AppName(string app) => app switch
    {
        "meeting-minutes" => "Meeting Minutes",
        "employee-onboarding" => "Employee Onboarding",
        "business-calendar" => "Business Calendar",
        "business-checklists" => "Business Checklists",
        _ => app,
    };

    public static string TypeName(ResourceType type) => type switch
    {
        ResourceType.MeetingRoom => "room",
        ResourceType.Workstation => "desk",
        _ => "shared",
    };

    private static ResourceType? ParseType(string text) => text switch
    {
        "room" => ResourceType.MeetingRoom,
        "desk" => ResourceType.Workstation,
        "shared" => ResourceType.SharedResource,
        _ => null,
    };

    /// <summary>The contract's reason for a rule that refuses a time.</summary>
    public static string Reason(BookingProblem problem) => problem switch
    {
        BookingProblem.Overlap => "booked",
        BookingProblem.Unavailable or BookingProblem.ResourceInactive => "unavailable",
        BookingProblem.Closed => "closed",
        BookingProblem.OutsideOpeningHours => "outside_opening_hours",
        BookingProblem.InPast => "in_past",
        BookingProblem.TooFarAhead => "too_far_ahead",
        BookingProblem.TooLong => "too_long",
        BookingProblem.OverCapacity => "over_capacity",
        BookingProblem.NotOnGrid => "not_on_grid",
        BookingProblem.NonexistentTime => "nonexistent_time",
        BookingProblem.Ended => "ended",
        _ => "not_bookable",
    };

    private static string Message(string language, BookingProblem problem, string? detail) =>
        Text.Format(language, "booking.problem." + problem, detail ?? "");

    private static IResult Refused(string language, BookingException e) => e.Problem switch
    {
        BookingProblem.NotFound => NotFound(language),
        BookingProblem.Forbidden => Results.Json(new SuiteBookingError("forbidden", Message(language, e.Problem, null)), statusCode: StatusCodes.Status403Forbidden),
        BookingProblem.VersionMismatch => VersionMismatch(language),
        BookingProblem.InvalidRange or BookingProblem.InvalidTitle or BookingProblem.InvalidOrganizer => Invalid(language, Message("en", e.Problem, e.Detail)),
        _ => NotBookable(language, e.Problem, e.Detail),
    };

    private static IResult NotBookable(string language, BookingProblem problem, string? detail) =>
        NotBookable(Reason(problem), Message(language, problem, detail));

    private static IResult NotBookable(string reason, string message) =>
        Results.Json(new SuiteBookingError("not_bookable", message, reason), statusCode: StatusCodes.Status409Conflict);

    private static IResult NotFound(string language) =>
        Results.Json(new SuiteBookingError("not_found", Text.Get(language, "booking.problem.NotFound")), statusCode: StatusCodes.Status404NotFound);

    private static IResult VersionMismatch(string language) =>
        Results.Json(new SuiteBookingError("version_mismatch", Text.Get(language, "booking.problem.VersionMismatch")),
            statusCode: StatusCodes.Status412PreconditionFailed);

    private static IResult Invalid(string language, string detail) =>
        Results.Json(new SuiteBookingError("validation", Text.Get(language, "suite.api.invalid"), Detail: detail), statusCode: StatusCodes.Status400BadRequest);
}
