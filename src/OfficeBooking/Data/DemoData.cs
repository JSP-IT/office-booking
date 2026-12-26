using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Data;

/// <summary>
/// The example data that the JSP-IT Business Suite adds and removes with one button: the meeting rooms, desks and shared
/// resources of a small Finnish company, fictitious colleagues and their bookings around today, and bookings of the
/// person who pressed the button. Every row it adds is marked <c>IsDemo</c>, and <see cref="RemoveAsync"/> removes
/// exactly those rows. Existing records are never changed when the data is added.
/// </summary>
public static class DemoData
{
    /// <summary>The email domain of the demo users: the .invalid top-level domain is never a real, verified address.</summary>
    public const string EmailDomain = "demo.invalid";

    /// <summary>
    /// Adds one fresh set of demo data in one transaction, after removing an earlier set. Returns the number of demo rows
    /// now stored and the resources whose bookings changed.
    /// </summary>
    public static async Task<(int Items, List<int> Resources)> ReplaceAsync(IDbContextFactory<BookingDbContext> dbFactory, int callerId,
        OfficeClock clock, string language, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await RemoveAsync(db, ct);
        changed.AddRange(await AddAsync(db, callerId, clock, language, ct));
        var items = await CountAsync(db, ct);
        await tx.CommitAsync(ct);
        return (items, changed);
    }

    /// <summary>
    /// Removes the demo data in one transaction. Returns the number of demo rows left and the resources whose bookings
    /// changed.
    /// </summary>
    public static async Task<(int Items, List<int> Resources)> ClearAsync(IDbContextFactory<BookingDbContext> dbFactory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dbFactory);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await RemoveAsync(db, ct);
        var items = await CountAsync(db, ct);
        await tx.CommitAsync(ct);
        return (items, changed);
    }

    /// <summary>The number of demo rows stored now.</summary>
    public static async Task<int> CountAsync(BookingDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.Users.CountAsync(u => u.IsDemo, ct)
            + await db.Resources.CountAsync(r => r.IsDemo, ct)
            + await db.Equipment.CountAsync(e => e.IsDemo, ct)
            + await db.BookingSeries.CountAsync(s => s.IsDemo, ct)
            + await db.Bookings.CountAsync(b => b.IsDemo, ct)
            + await db.UnavailablePeriods.CountAsync(p => p.IsDemo, ct);
    }

    /// <summary>
    /// Removes every demo row and nothing else. Real records keep what they cannot be without: a demo resource that has
    /// real bookings or unavailable periods stays (as the app never deletes a booked resource), and so does a demo user
    /// who organizes real bookings; both become ordinary records. Other references to demo rows are cleared, as when the
    /// app deletes the thing: who cancelled a booking, the series of a booking, and equipment of a real resource.
    /// Returns the resources whose bookings changed. Runs in the caller's transaction; the suite import uses it too.
    /// </summary>
    internal static async Task<List<int>> RemoveAsync(BookingDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Resources
            .Where(r => r.IsDemo && (db.Bookings.Any(b => b.ResourceId == r.Id && !b.IsDemo)
                || db.UnavailablePeriods.Any(p => p.ResourceId == r.Id && !p.IsDemo)))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsDemo, false), ct);
        await db.Users
            .Where(u => u.IsDemo && db.Bookings.Any(b => b.OrganizerId == u.Id && !b.IsDemo))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDemo, false), ct);
        await db.Bookings
            .Where(b => !b.IsDemo && db.Users.Any(u => u.Id == b.CancelledById && u.IsDemo))
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.CancelledById, (int?)null), ct);
        await db.Bookings
            .Where(b => !b.IsDemo && db.BookingSeries.Any(s => s.Id == b.SeriesId && s.IsDemo))
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.SeriesId, (int?)null), ct);

        var resourceIds = await db.Bookings.Where(b => b.IsDemo).Select(b => b.ResourceId).Distinct().ToListAsync(ct);
        await db.Bookings.Where(b => b.IsDemo).ExecuteDeleteAsync(ct);
        await db.BookingSeries.Where(s => s.IsDemo).ExecuteDeleteAsync(ct);
        await db.UnavailablePeriods.Where(p => p.IsDemo).ExecuteDeleteAsync(ct);
        // The equipment links of the resources go with them, and the links of demo equipment with the equipment.
        await db.Resources.Where(r => r.IsDemo).ExecuteDeleteAsync(ct);
        await db.Equipment.Where(e => e.IsDemo).ExecuteDeleteAsync(ct);
        await db.Users.Where(u => u.IsDemo).ExecuteDeleteAsync(ct);
        return resourceIds;
    }

    /// <summary>
    /// Adds one set of demo data, with the days relative to today in the clock's time zone and the texts in the
    /// language. The person behind <paramref name="callerId"/> gets bookings of their own: today (one still to come),
    /// in the coming days and weeks, in the past, a weekly meeting, and one that an administrator cancelled earlier
    /// today. Returns the resources that got bookings.
    /// </summary>
    private static async Task<List<int>> AddAsync(BookingDbContext db, int callerId, OfficeClock clock, string language, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(clock);
        var fi = Localization.Text.Normalize(language) == "fi";
        string T(string finnish, string english) => fi ? finnish : english;
        var now = clock.UtcNow;
        var today = clock.Today;
        var caller = await db.Users.SingleAsync(u => u.Id == callerId, ct);

        // Fictitious colleagues who cannot sign in: no password, no single sign-on account, inactive.
        var emails = (await db.Users.Select(u => u.Email).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        User Person(string first, string last, UserRole role = UserRole.Employee)
        {
            var local = Ascii($"{first}.{last}");
            var email = $"{local}@{EmailDomain}";
            for (var n = 2; !emails.Add(email); n++)
            {
                email = $"{local}{n.ToString(CultureInfo.InvariantCulture)}@{EmailDomain}";
            }
            var user = new User
            {
                Name = $"{first} {last}",
                Email = email,
                Role = role,
                Locale = fi ? "fi" : "en",
                IsActive = false,
                EmailConfirmations = false,
                CreatedUtc = now.AddDays(-120),
                IsDemo = true,
            };
            db.Users.Add(user);
            return user;
        }
        var maija = Person("Maija", "Virtanen", UserRole.Admin);
        var juha = Person("Juha", "Nieminen");
        var anna = Person("Anna", "Mäkinen");
        var mikko = Person("Mikko", "Rantanen");
        var laura = Person("Laura", "Hämäläinen");
        var timo = Person("Timo", "Korhonen");

        // Equipment that already exists under the same name is used as it is.
        var equipment = await db.Equipment.ToDictionaryAsync(e => e.Name, StringComparer.Ordinal, ct);
        EquipmentItem Item(string finnish, string english)
        {
            var name = T(finnish, english);
            if (!equipment.TryGetValue(name, out var item))
            {
                item = new EquipmentItem { Name = name, IsDemo = true };
                db.Equipment.Add(item);
                equipment[name] = item;
            }
            return item;
        }
        var display = Item("Näyttö", "Display screen");
        var video = Item("Videoneuvottelu", "Video conferencing");
        var whiteboard = Item("Valkotaulu", "Whiteboard");
        var dock = Item("Telakka", "Docking station");
        var standing = Item("Sähköpöytä", "Height-adjustable desk");
        var projector = Item("Videotykki", "Projector");

        // A name that a real resource already has gets a suffix: resource names are unique.
        var names = (await db.Resources.Select(r => r.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var resources = new List<Resource>();
        Resource Add(ResourceType type, string finnish, string english, int capacity, string locationFi, string locationEn,
            string? descriptionFi, string? descriptionEn, int? maxMinutes, params EquipmentItem[] items)
        {
            var name = T(finnish, english);
            for (var n = 1; !names.Add(name); n++)
            {
                var suffix = n == 1 ? T("esimerkki", "example") : T($"esimerkki {n}", $"example {n}");
                name = $"{T(finnish, english)} ({suffix})";
            }
            var resource = new Resource
            {
                Name = name,
                Type = type,
                Capacity = capacity,
                Location = T(locationFi, locationEn),
                Description = descriptionFi is null ? null : T(descriptionFi, descriptionEn!),
                MaxBookingMinutes = maxMinutes,
                Equipment = [.. items],
                CreatedUtc = now.AddDays(-120),
                IsDemo = true,
            };
            db.Resources.Add(resource);
            resources.Add(resource);
            return resource;
        }
        var saimaa = Add(ResourceType.MeetingRoom, "Neuvotteluhuone Saimaa", "Meeting room Saimaa", 10, "2. krs", "2nd floor",
            "Suurin neuvotteluhuone: asiakastilaisuudet ja koulutukset.", "The largest meeting room: customer events and training.", null,
            display, video, whiteboard);
        var paijanne = Add(ResourceType.MeetingRoom, "Neuvotteluhuone Päijänne", "Meeting room Päijänne", 6, "2. krs", "2nd floor",
            "Valoisa huone pihan puolella.", "A bright room facing the courtyard.", null, display, whiteboard);
        var inari = Add(ResourceType.MeetingRoom, "Neuvotteluhuone Inari", "Meeting room Inari", 4, "3. krs", "3rd floor",
            null, null, null, display);
        var booth = Add(ResourceType.MeetingRoom, "Puhelinkoppi", "Phone booth", 1, "3. krs", "3rd floor",
            "Puhelut ja etäpalaverit.", "Phone calls and remote meetings.", 120);
        var desks = Enumerable.Range(1, 6).Select(i => Add(ResourceType.Workstation,
            $"Työpiste B{i.ToString(CultureInfo.InvariantCulture)}", $"Desk B{i.ToString(CultureInfo.InvariantCulture)}", 1,
            "3. krs, avotila", "3rd floor, open office", null, null, null, i <= 3 ? [dock, standing] : [dock])).ToArray();
        var van = Add(ResourceType.SharedResource, "Huoltoauto", "Service van", 3, "Piha, paikka 2", "Yard, space 2",
            "Avaimet vastaanotosta. Tankkaa palautettaessa.", "Keys from the reception. Refuel before returning.", 480);
        var portable = Add(ResourceType.SharedResource, "Kannettava videotykki", "Portable projector", 1, "Vastaanotto", "Reception",
            "Laukussa kaapelit ja kaukosäädin.", "Cables and the remote control are in the bag.", null, projector);

        var bookings = new List<Booking>();
        DateTime At(DateOnly date, int minute) => clock.ToUtc(date, minute, GapHandling.ShiftForward)!.Value;
        Booking Book(Resource resource, User organizer, DateOnly date, int startMinute, int minutes, string finnish, string english,
            int? attendees = null, bool isPrivate = false, BookingSeries? series = null)
        {
            var start = At(date, startMinute);
            // Made some days before it starts, and never later than now.
            var created = (start < now ? start : now).AddDays(-(3 + (bookings.Count % 9))).AddMinutes(-(bookings.Count * 37 % 300));
            var booking = new Booking
            {
                Resource = resource,
                Organizer = organizer,
                Title = T(finnish, english),
                StartUtc = start,
                EndUtc = At(date, Math.Min(startMinute + minutes, 1440)),
                Attendees = attendees,
                IsPrivate = isPrivate,
                Series = series,
                CreatedUtc = created,
                UpdatedUtc = created,
                IsDemo = true,
            };
            db.Bookings.Add(booking);
            bookings.Add(booking);
            return booking;
        }
        void Cancel(Booking booking, User by, DateTime at)
        {
            booking.Status = BookingStatus.Cancelled;
            booking.CancelledBy = by;
            booking.CancelledUtc = at;
            booking.UpdatedUtc = at;
            booking.Sequence = 1;
        }

        // The nth working day (Monday to Friday) after today, or before it for a negative n.
        DateOnly Work(int n)
        {
            var day = today;
            for (var left = Math.Abs(n); left > 0;)
            {
                day = day.AddDays(Math.Sign(n));
                if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                {
                    left--;
                }
            }
            return day;
        }

        // The caller's weekly team meeting on Mondays, from three weeks ago to four weeks ahead.
        var monday = Recurrence.StartOfWeek(today);
        var weekly = new BookingSeries
        {
            Frequency = RecurrenceFrequency.Weekly,
            Interval = 1,
            Weekdays = WeekdaySet.Monday,
            UntilDate = monday.AddDays(28),
            CreatedUtc = At(monday.AddDays(-24), 10 * 60),
            IsDemo = true,
        };
        for (var week = -3; week <= 4; week++)
        {
            Book(saimaa, caller, monday.AddDays(7 * week), 9 * 60, 60, "Viikkopalaveri", "Weekly team meeting", attendees: 8, series: weekly);
        }

        // The caller today: a desk for the day and a meeting that is still to come (or under way late in the evening).
        var nowMinute = clock.LocalMinute(now);
        var meetingStart = Math.Clamp((((nowMinute + 29) / 30) * 30) + 30, 9 * 60, 1440 - 60);
        Book(desks[0], caller, today, 8 * 60, 480, "Toimistopäivä", "Office day");
        Book(paijanne, caller, today, meetingStart, 60, "Tarjouspalaveri asiakkaan kanssa", "Quotation meeting with a customer", attendees: 4);
        // The caller in the coming days and weeks, and earlier.
        Book(desks[0], caller, Work(1), 8 * 60, 480, "Toimistopäivä", "Office day");
        Book(inari, caller, Work(3), 13 * 60, 60, "Kehityskeskustelu", "Development discussion", attendees: 2, isPrivate: true);
        Book(saimaa, caller, Work(9), 12 * 60, 180, "Asiakaskoulutus: uusi tilausjärjestelmä", "Customer training: the new ordering system", attendees: 10);
        Book(van, caller, Work(14), 8 * 60, 240, "Asennuskäynti Lahdessa", "Installation visit in Lahti");
        Book(paijanne, caller, Work(-2), 10 * 60, 60, "Projektipalaveri", "Project meeting", attendees: 5);
        Book(desks[0], caller, Work(-5), 8 * 60, 480, "Toimistopäivä", "Office day");
        // The office manager cancelled one of the caller's bookings earlier today (an activity item of today's feed).
        var startOfToday = clock.DayRange(today).Start;
        var cancelledAt = now - TimeSpan.FromTicks(Math.Min(TimeSpan.FromHours(2).Ticks, (now - startOfToday).Ticks / 2));
        Cancel(Book(paijanne, caller, Work(2), 14 * 60, 60, "Tuote-esittely asiakkaalle", "Product demo for a customer", attendees: 3), maija, cancelledAt);

        // Colleagues today.
        Book(saimaa, juha, today, (10 * 60) + 30, 90, "Myyntitiimin palaveri", "Sales team meeting", attendees: 6);
        Book(desks[1], anna, today, 8 * 60, 480, "Toimistopäivä", "Office day");
        Book(desks[2], timo, today, 9 * 60, 480, "Toimistopäivä", "Office day");
        Book(booth, laura, today, 13 * 60, 30, "Asiakaspuhelu", "Customer call", isPrivate: true);
        Book(van, mikko, today, (7 * 60) + 30, 210, "Huoltokäynti Espoossa", "Service visit in Espoo");
        Book(inari, laura, today, 14 * 60, 60, "Rekrytointihaastattelu", "Recruitment interview", attendees: 2, isPrivate: true);
        // Colleagues in the coming weeks.
        Book(saimaa, juha, Work(1), 13 * 60, 120, "Myyntikoulutus", "Sales training", attendees: 9);
        Book(portable, anna, Work(2), 9 * 60, 420, "Asiakastilaisuus", "Customer event");
        Book(desks[2], mikko, Work(2), 8 * 60, 480, "Toimistopäivä", "Office day");
        Book(paijanne, maija, Work(3), 10 * 60, 60, "Budjettipalaveri", "Budget meeting", attendees: 4);
        Book(desks[3], juha, Work(4), 8 * 60, 240, "Toimistopäivä", "Office day");
        Book(van, mikko, Work(6), 8 * 60, 480, "Asennuskeikka Tampereella", "Installation job in Tampere");
        Book(saimaa, maija, Work(11), 13 * 60, 180, "Henkilöstöinfo", "All-hands meeting", attendees: 10);
        Book(paijanne, juha, Work(18), 9 * 60, 180, "Myynnin kvartaalisuunnittelu", "Sales quarterly planning", attendees: 5);
        Book(saimaa, anna, Work(30), (10 * 60) + 30, 330, "Asiakaspäivä", "Customer day", attendees: 10);
        // Colleagues earlier.
        Book(saimaa, timo, Work(-1), 13 * 60, 60, "Toimittajatapaaminen", "Supplier meeting", attendees: 3);
        Book(inari, maija, Work(-3), 9 * 60, 60, "Tilinpäätöspalaveri", "Financial statements meeting", attendees: 3);
        Book(van, mikko, Work(-4), 8 * 60, 420, "Asennuskeikka Vantaalla", "Installation job in Vantaa");
        Book(paijanne, juha, Work(-7), 13 * 60, 60, "Asiakastapaaminen", "Customer meeting", attendees: 3);
        Book(saimaa, anna, Work(-10), (10 * 60) + 30, 90, "Kvartaalikatsaus", "Quarterly review", attendees: 8);
        var call = Book(inari, juha, Work(-5), 15 * 60, 60, "Puhelinneuvottelu", "Conference call");
        Cancel(call, juha, call.StartUtc.AddDays(-1));

        db.UnavailablePeriods.Add(new UnavailablePeriod
        {
            Resource = saimaa,
            StartUtc = At(Work(5), 12 * 60),
            EndUtc = At(Work(5), 14 * 60),
            Reason = T("Näytön huolto", "Display maintenance"),
            IsDemo = true,
        });

        await db.SaveChangesAsync(ct);
        return [.. resources.Select(r => r.Id)];
    }

    /// <summary>"maija.virtanen" from "Maija.Virtanen", without the dots of ä and ö.</summary>
    private static string Ascii(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(char.ToLowerInvariant(c));
            }
        }
        return plain.ToString();
    }
}
