using System.Threading.Channels;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MimeKit;
using OfficeBooking.Calendar;
using OfficeBooking.Data;
using OfficeBooking.Domain;
using OfficeBooking.Localization;
using OfficeBooking.Scheduling;

namespace OfficeBooking.Email;

/// <summary>Sends one email message. Replaced in tests.</summary>
public interface IEmailTransport
{
    Task SendAsync(MimeMessage message, CancellationToken ct);
}

public sealed class SmtpTransport(IOptions<EmailOptions> options) : IEmailTransport
{
    public async Task SendAsync(MimeMessage message, CancellationToken ct)
    {
        var o = options.Value;
        using var client = new SmtpClient();
        var security = o.Security switch
        {
            SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
            SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
            SmtpSecurity.None => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTlsWhenAvailable,
        };
        await client.ConnectAsync(o.Host!, o.Port, security, ct);
        if (!string.IsNullOrEmpty(o.Username))
        {
            await client.AuthenticateAsync(o.Username, o.Password ?? "", ct);
        }
        await client.SendAsync(message, ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>The transport of isolated mode: it refuses every message without a connection to a mail server.</summary>
public sealed class RefusingTransport : IEmailTransport
{
    public Task SendAsync(MimeMessage message, CancellationToken ct) =>
        Task.FromException(new InvalidOperationException("Isolated mode: email is off."));
}

/// <summary>
/// Sends booking confirmations and cancellations by email, with an iCalendar attachment, to organizers who have
/// not turned them off. Messages are queued and sent in the background, so a slow or unavailable mail server never
/// delays a booking. Does nothing when email is not configured. The demo data of JSP-IT Business Suite never sends
/// email: its bookings are left out, and so are its fictitious users, whose addresses end in .invalid.
/// </summary>
public sealed class EmailNotifier(
    IOptions<EmailOptions> options,
    IDbContextFactory<BookingDbContext> dbFactory,
    SettingsService settings,
    IEmailTransport transport,
    ILogger<EmailNotifier> logger) : BackgroundService, IBookingNotifier
{
    private readonly Channel<(BookingChange Change, IReadOnlyList<int> Ids)> queue =
        Channel.CreateBounded<(BookingChange, IReadOnlyList<int>)>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(BookingChange change, IReadOnlyList<int> bookingIds)
    {
        if (options.Value.Enabled && bookingIds.Count > 0)
        {
            queue.Writer.TryWrite((change, bookingIds));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (change, ids) in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (await BuildAsync(change, ids, stoppingToken) is { } message)
                {
                    await transport.SendAsync(message, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Booking ids only: the log never contains titles, notes or addresses.
                Log.EmailFailed(logger, ex, ids);
            }
        }
    }

    /// <summary>The message about the change of the bookings, or null when no one is to get one.</summary>
    public async Task<MimeMessage?> BuildAsync(BookingChange change, IReadOnlyList<int> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var bookings = await db.Bookings.AsNoTracking().Include(b => b.Resource).Include(b => b.Organizer)
            .Where(b => ids.Contains(b.Id) && !b.IsDemo).OrderBy(b => b.StartUtc).ToListAsync(ct);
        var organizer = bookings.FirstOrDefault()?.Organizer;
        if (organizer is null || !organizer.IsActive || !organizer.EmailConfirmations || organizer.IsDemo
            || organizer.Email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var o = options.Value;
        var language = organizer.Locale;
        var clock = settings.Clock;
        var first = bookings[0];
        var subjectKey = change switch
        {
            BookingChange.Created => "email.subject.created",
            BookingChange.Updated => "email.subject.updated",
            _ => "email.subject.cancelled",
        };

        var lines = new List<string>
        {
            Text.Format(language, "email.greeting", organizer.Name),
            "",
            Text.Get(language, subjectKey.Replace("subject", "intro", StringComparison.Ordinal)),
            "",
            $"{Text.Get(language, "booking.title")}: {first.Title}",
            $"{Text.Get(language, "booking.resource")}: {Where(first.Resource)}",
        };
        foreach (var booking in bookings)
        {
            var start = clock.ToLocal(booking.StartUtc);
            var end = clock.ToLocal(booking.EndUtc);
            lines.Add($"  • {start.ToString("d", Text.Culture(language))} {start:HH:mm}–{end:HH:mm}");
        }
        if (!string.IsNullOrWhiteSpace(o.AppUrl))
        {
            lines.Add("");
            lines.Add($"{o.AppUrl.TrimEnd('/')}/bookings/{first.Id}");
        }
        lines.Add("");
        lines.Add(Text.Get(language, "email.footer"));

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(string.IsNullOrWhiteSpace(o.FromName) ? Text.Get(language, "app.name") : o.FromName, o.From!));
        message.To.Add(new MailboxAddress(organizer.Name, organizer.Email));
        message.Subject = Text.Format(language, subjectKey, first.Title, first.Resource.Name);

        var cancelled = change == BookingChange.Cancelled;
        var ics = ICalendar.Write(
            bookings.Select(b => new IcsEvent(b.Uid, b.Sequence, b.StartUtc, b.EndUtc, b.Title, Where(b.Resource), b.Notes, cancelled, clock.UtcNow)),
            first.Resource.Name,
            cancelled ? "CANCEL" : "PUBLISH");
        var body = new BodyBuilder { TextBody = string.Join("\n", lines) };
        body.Attachments.Add("booking.ics", System.Text.Encoding.UTF8.GetBytes(ics), ContentType.Parse(ICalendar.ContentType));
        message.Body = body.ToMessageBody();
        return message;
    }

    private static string Where(Resource resource) =>
        string.IsNullOrWhiteSpace(resource.Location) ? resource.Name : $"{resource.Name}, {resource.Location}";
}
