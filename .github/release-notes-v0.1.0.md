First release of Office Booking, a self-hosted booking system for meeting rooms, desks and shared resources for small and medium-sized businesses. Employees find a free space for a time and a number of people and book it in one click; administrators manage resources, opening hours, holidays and users. Finnish and English.

## Highlights

- **Find a space**: availability of every resource for the chosen time and number of people, with filters for type and equipment, a day bar of free and booked times, and the next free time of busy resources.
- **Calendars**: day, week and month views with free, own, booked and unavailable times; click a free slot to book. Calendars update live.
- **Recurring bookings**: every open day or weekly on chosen weekdays, with a preview of every date and the option to skip dates that are already booked.
- **No double bookings**: every rule is checked on the server, and the database itself rejects overlapping bookings (PostgreSQL exclusion constraint, SQLite triggers), also for simultaneous requests.
- **Correct times**: one office time zone, UTC storage, and explicit handling of daylight-saving changes; a weekly 09:00 meeting stays at 09:00.
- **Opening hours and unavailable periods** for the whole office or one resource, with a preview of affected bookings.
- **Calendar integration**: `.ics` downloads, a personal calendar subscription, and optional email confirmations with a calendar attachment.
- **Privacy and security**: employee and administrator roles, private bookings, automatic deletion of old bookings, data export, account lockout, rate limiting, strict Content Security Policy. No external services or telemetry.
- **Self-hosted**: Docker image and Compose setup; SQLite by default, PostgreSQL supported.

## Getting started

```bash
git clone https://github.com/JSP-IT/office-booking.git
cd office-booking
docker compose up -d
```

Open http://localhost:8080 and create the administrator account. Start with `SAMPLE_DATA=true` to try it with sample data (sign in as `admin@example.com` or `employee@example.com` with the password `demo-password`). See the [README](https://github.com/JSP-IT/office-booking#readme) for resource configuration, booking examples, PostgreSQL and installing without Docker.

## Downloads

`office-booking-v0.1.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.
