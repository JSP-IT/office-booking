using Microsoft.EntityFrameworkCore;
using OfficeBooking.Auth;
using OfficeBooking.Domain;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Data;

/// <summary>
/// Fictional sample data for trying the application: users, equipment, ten resources and bookings around today.
/// All users have the password "demo-password". Never use it in production.
/// </summary>
public static class SampleData
{
    public const string Password = "demo-password";

    private static readonly string[] DeskCodes = ["A1", "A2", "A3", "A4"];

    public static async Task SeedAsync(BookingDbContext db, TimeProvider time, string language)
    {
        var fi = Localization.Text.Normalize(language) == "fi";
        string T(string finnish, string english) => fi ? finnish : english;

        var settings = await db.Settings.SingleAsync();
        settings.OrganizationName = T("Esimerkki Oy", "Example Ltd");
        var clock = new OfficeClock(OfficeClock.FindZone(settings.TimeZoneId), time);

        User Person(string email, string finnish, string english, UserRole role = UserRole.Employee)
        {
            var user = new User { Name = T(finnish, english), Email = email, Role = role, Locale = fi ? "fi" : "en" };
            AccountService.SetPassword(user, Password);
            db.Users.Add(user);
            return user;
        }
        var admin = Person("admin@example.com", "Hanna Hallinto", "Helen Admin", UserRole.Admin);
        var employee = Person("employee@example.com", "Eeva Esimerkki", "Emma Employee");
        var oliver = Person("oliver@example.com", "Olli Oksanen", "Oliver Oak");
        var sofia = Person("sofia@example.com", "Sofia Salo", "Sofia Stone");
        var leo = Person("leo@example.com", "Leo Laine", "Leo Lake");

        EquipmentItem Item(string finnish, string english)
        {
            var item = new EquipmentItem { Name = T(finnish, english) };
            db.Equipment.Add(item);
            return item;
        }
        var display = Item("Näyttö", "Display screen");
        var projector = Item("Videotykki", "Projector");
        var video = Item("Videoneuvottelu", "Video conferencing");
        var whiteboard = Item("Valkotaulu", "Whiteboard");
        var dock = Item("Telakka", "Docking station");
        var monitors = Item("Kaksi näyttöä", "Two monitors");
        var standing = Item("Sähköpöytä", "Height-adjustable desk");

        Resource Add(ResourceType type, string finnish, string english, int capacity, string? locationFi, string? locationEn,
            string? descriptionFi, string? descriptionEn, int? maxMinutes, params EquipmentItem[] equipment)
        {
            var resource = new Resource
            {
                Name = T(finnish, english),
                Type = type,
                Capacity = capacity,
                Location = locationFi is null ? null : T(locationFi, locationEn!),
                Description = descriptionFi is null ? null : T(descriptionFi, descriptionEn!),
                MaxBookingMinutes = maxMinutes,
                Equipment = [.. equipment],
            };
            db.Resources.Add(resource);
            return resource;
        }
        var spruce = Add(ResourceType.MeetingRoom, "Neuvotteluhuone Kuusi", "Meeting room Spruce", 8, "2. krs", "2nd floor",
            "Valoisa neuvotteluhuone pihan puolella.", "Bright meeting room facing the courtyard.", null, display, video, whiteboard);
        var pine = Add(ResourceType.MeetingRoom, "Neuvotteluhuone Mänty", "Meeting room Pine", 4, "2. krs", "2nd floor",
            null, null, null, display);
        var birch = Add(ResourceType.MeetingRoom, "Neuvotteluhuone Koivu", "Meeting room Birch", 14, "1. krs", "1st floor",
            "Suurin huone: koulutukset ja asiakastilaisuudet.", "The largest room: training and customer events.", null, projector, video, whiteboard);
        var quiet = Add(ResourceType.MeetingRoom, "Hiljainen huone", "Quiet room", 1, "2. krs", "2nd floor",
            "Puhelut ja keskittymistä vaativa työ.", "Phone calls and focused work.", 120, display);
        var desks = DeskCodes.Select((code, i) => Add(ResourceType.Workstation,
            $"Työpiste {code}", $"Desk {code}", 1, "3. krs, avotila", "3rd floor, open office", null, null, null,
            i < 2 ? [dock, monitors, standing] : [dock, monitors])).ToArray();
        var van = Add(ResourceType.SharedResource, "Pakettiauto", "Company van", 3, "Piha, paikka 4", "Yard, space 4",
            "Avaimet vastaanotosta. Tankkaa palautettaessa.", "Keys from the reception. Refuel before returning.", 480);
        await db.SaveChangesAsync();

        var today = clock.Today;
        var monday = Recurrence.StartOfWeek(today);
        DateOnly Day(int weekOffset, DayOfWeek day) => monday.AddDays((weekOffset * 7) + (((int)day + 6) % 7));
        var now = clock.UtcNow;

        void Book(Resource resource, User organizer, DateOnly date, int startHour, int startMinute, int durationMinutes,
            string finnish, string english, bool isPrivate = false, int? attendees = null, BookingSeries? series = null)
        {
            var start = clock.ToUtc(date, (startHour * 60) + startMinute, GapHandling.ShiftForward)!.Value;
            db.Bookings.Add(new Booking
            {
                Resource = resource,
                Organizer = organizer,
                Title = T(finnish, english),
                StartUtc = start,
                EndUtc = start.AddMinutes(durationMinutes),
                IsPrivate = isPrivate,
                Attendees = attendees,
                Series = series,
                CreatedUtc = now.AddDays(-14),
                UpdatedUtc = now.AddDays(-14),
            });
        }

        // A weekly team meeting for eight weeks, from last week onwards.
        var weekly = new BookingSeries
        {
            Frequency = RecurrenceFrequency.Weekly,
            Interval = 1,
            Weekdays = WeekdaySet.Monday,
            UntilDate = Day(6, DayOfWeek.Monday),
        };
        for (var week = -1; week <= 6; week++)
        {
            Book(spruce, admin, Day(week, DayOfWeek.Monday), 9, 0, 60, "Viikkopalaveri", "Weekly team meeting", attendees: 7, series: weekly);
        }

        for (var week = -1; week <= 1; week++)
        {
            Book(pine, employee, Day(week, DayOfWeek.Tuesday), 10, 0, 60, "Asiakaspalvelun tiimipalaveri", "Customer service team meeting", attendees: 4);
            Book(birch, oliver, Day(week, DayOfWeek.Wednesday), 13, 0, 120, "Myyntikoulutus", "Sales training", attendees: 12);
            Book(desks[0], employee, Day(week, DayOfWeek.Wednesday), 8, 0, 480, "Etätyöpäivän sijaan toimistolla", "Office day");
            Book(desks[1], sofia, Day(week, DayOfWeek.Thursday), 8, 0, 480, "Työpiste", "Desk");
            Book(quiet, leo, Day(week, DayOfWeek.Thursday), 14, 0, 60, "Rekrytointihaastattelu", "Recruitment interview", isPrivate: true);
        }

        // This week and next week: a busy office with something for every resource.
        foreach (var week in new[] { 0, 1 })
        {
            Book(spruce, sofia, Day(week, DayOfWeek.Tuesday), 13, 0, 90, "Tuotesuunnittelu", "Product planning", attendees: 6);
            Book(spruce, leo, Day(week, DayOfWeek.Thursday), 10, 0, 60, "Kehityskeskustelu", "Development discussion", isPrivate: true, attendees: 2);
            Book(pine, oliver, Day(week, DayOfWeek.Monday), 13, 30, 60, "Asiakastapaaminen: Tilitoimisto", "Customer meeting: accounting firm", attendees: 3);
            Book(pine, admin, Day(week, DayOfWeek.Friday), 9, 0, 45, "Kuukausiraportti", "Monthly report");
            Book(birch, admin, Day(week, DayOfWeek.Friday), 14, 0, 120, "Henkilöstöinfo", "All-hands meeting", attendees: 14);
            Book(desks[2], oliver, Day(week, DayOfWeek.Monday), 8, 0, 480, "Työpiste", "Desk");
            Book(desks[0], sofia, Day(week, DayOfWeek.Tuesday), 9, 0, 240, "Työpiste", "Desk");
            Book(desks[3], leo, Day(week, DayOfWeek.Wednesday), 12, 0, 300, "Työpiste", "Desk");
            Book(van, oliver, Day(week, DayOfWeek.Thursday), 8, 0, 240, "Asennuskeikka Espoossa", "Installation job in Espoo");
        }

        // Today is shown first in the calendar, so it gets a few bookings of its own (on working days).
        if (clock.LocalNow.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && today.DayOfWeek != DayOfWeek.Monday)
        {
            Book(quiet, employee, today, 11, 0, 30, "Asiakaspuhelu", "Customer call");
            Book(desks[2], employee, today, 8, 0, 300, "Työpiste", "Desk");
        }

        db.UnavailablePeriods.Add(new UnavailablePeriod
        {
            Resource = birch,
            StartUtc = clock.ToUtc(Day(1, DayOfWeek.Thursday), 12 * 60)!.Value,
            EndUtc = clock.ToUtc(Day(1, DayOfWeek.Thursday), 16 * 60)!.Value,
            Reason = T("Videotykin huolto", "Projector maintenance"),
        });
        var christmas = new DateOnly(today.Year, 12, 24);
        if (christmas < today)
        {
            christmas = christmas.AddYears(1);
        }
        db.UnavailablePeriods.Add(new UnavailablePeriod
        {
            StartUtc = clock.ToUtc(christmas, 0)!.Value,
            EndUtc = clock.ToUtc(christmas.AddDays(3), 0)!.Value,
            Reason = T("Joulupyhät: toimisto suljettu", "Christmas holidays: office closed"),
        });

        await db.SaveChangesAsync();
    }
}
