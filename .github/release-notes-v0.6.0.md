Office Booking 0.6.0 lets the other apps of [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) book rooms and desks: Meeting Minutes books a meeting room for a meeting, and Employee Onboarding a desk or room for a newcomer's first days.

## Highlights

- **Availability** `GET /api/suite/bookings/availability`: the resources in use, each with whether it can be booked for a time (`start` and `end`) or a whole working day (`date`, the opening hours), and if not, why (`booked`, `closed`, `over_capacity` and so on) with a message in Finnish or English. Filter by `type` (`room`, `desk`, `shared`) and number of `attendees`.
- **Booking** `POST /api/suite/bookings`: books for the person behind the access token, with exactly the rules of the app's own pages: the 15-minute steps, opening hours, unavailable periods, capacity, longest booking, booking horizon and no overlaps. Nobody books for someone else through it.
- **Safe to repeat**: an `Idempotency-Key` returns the booking made earlier instead of booking twice; the same key with another request is refused with 422.
- **Kept in step**: `GET`, `PUT` and `DELETE /api/suite/bookings/{id}` read, change and cancel the person's booking, with its `version` as the `ETag`; `If-Match` refuses a stale change with 412. Cancelling twice answers the same.
- **Where it came from**: a booking made from another app shows the app and the item there, with a link, on its page and in the personal data export. The suite export and import keep it, and `urlRewrites` change its address.
- **Fixed**: with PostgreSQL, simultaneous requests for the same time could end in an error page instead of "already booked".
- **Updated**: MailKit, which sends the email notifications, is now 5.1.0.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.6.0`.

## Upgrading

A database migration (SQLite and PostgreSQL) adds the source and the Idempotency-Key of a booking; it runs automatically at startup. No settings changes in Office Booking: the calling apps need its internal address. Without single sign-on the new endpoints answer 404, like the other suite endpoints.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.6.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
