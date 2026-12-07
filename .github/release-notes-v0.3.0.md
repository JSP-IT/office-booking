Office Booking 0.3.0 brings each person's bookings to the "Today" feed of the [JSP Business Suite](https://github.com/JSP-IT/jsp-business-suite) dashboard.

## Highlights

- **Suite feed endpoint** `GET /api/suite/feed?date=YYYY-MM-DD&tz=Europe/Helsinki`: the day's items and today's activity for the JSP Business Suite dashboard feed. It lists the person's own bookings of the day with their start, end and resource, and the person's bookings that an administrator cancelled during the day, with who cancelled them. Each item links to the booking.
- **Same access rules as the summary and My bookings**: the provider's access token, the person's role and a deactivated user are checked as for `GET /api/suite/summary`, and employees and administrators alike get only their own bookings.
- **Time zones**: the dashboard chooses the day and its time zone; without them the day is today in the organisation's time zone. A bad `date` or `tz` gives 400. Finnish and English texts, chosen by `Accept-Language`.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.3.0`.

## Upgrading

No settings or database changes (SQLite or PostgreSQL). Without single sign-on the feed answers 404, like the summary.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.3.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
