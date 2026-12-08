Office Booking 0.4.0 lets the [JSP Business Suite](https://github.com/JSP-IT/jsp-business-suite) fill the application with realistic demo data and remove it again, and gives the suite each person's agenda for a range of days.

## Highlights

- **Suite demo data** `GET`, `POST` and `DELETE /api/suite/demo`: an administrator adds the office of "Esimerkki Oy" ("Example Ltd"), with meeting rooms, desks, shared resources, fictitious colleagues and bookings around today, including the administrator's own bookings today, in the coming weeks and in the past. `POST` always leaves one fresh set, in Finnish or English as chosen by `Accept-Language`, with the days relative to today in the given time zone.
- **Marked and removable**: every demo row is marked in the database, existing records are never changed, and `DELETE` removes only the demo rows. A real booking that uses a demo room or a demo user keeps it as an ordinary record. Demo users cannot sign in, and the demo data never sends email.
- **Suite agenda endpoint** `GET /api/suite/agenda?from=YYYY-MM-DD&to=YYYY-MM-DD&tz=Europe/Helsinki`: the person's own bookings for up to 92 days, with the same items and ids as the feed, for calendars in the suite.
- **Same access rules as the summary and the feed**: the provider's access token, the person's role and a deactivated user are checked as before; adding and removing demo data needs the `admin` role.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.4.0`.

## Upgrading

A database migration (SQLite and PostgreSQL) adds the demo marking; it runs automatically at startup. No settings changes. Without single sign-on the new endpoints answer 404, like the summary.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.4.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
