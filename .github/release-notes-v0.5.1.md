Office Booking 0.5.1 lets [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) move all the booking data to another installation, for example from a hosted suite to your own server, with one export and one import. No lock-in.

0.5.1 is the first published release with these changes: the release build of 0.5.0 failed because a newer .NET SDK on the build machine broke the locked package restore, so the build now pins the SDK to the exact version in `global.json`.

## Highlights

- **Suite export** `GET /api/suite/export`: an administrator's access token gets the whole export document: settings, opening hours, equipment, resources, recurring series, bookings and unavailable periods with their original ids, and the users they refer to with their language and email setting. Demo data, passwords, security stamps, calendar feed tokens and single sign-on subjects are never in it. The same data always gives the same document.
- **Suite import** `POST /api/suite/import`: the document goes into an empty application in one transaction. Demo data is removed first, the settings and opening hours are replaced, and the records keep their ids and calendar ids, so links and calendar entries keep working. People are matched to existing users by email address; others are created without a password and linked at their first single sign-on. Nothing is emailed.
- **Safe by default**: the whole document is checked before anything is written, including overlapping bookings. An application with data of its own answers 409 `not_empty`, a document of another format or a newer version 400 `unsupported_format`, and a document that is not valid 400 `invalid_document` with the reason. Nothing is changed then. `GET /api/suite/import` tells beforehand whether the application is empty.
- **SQLite and PostgreSQL**: both are tested with a full round trip; on PostgreSQL the id sequences continue after the imported records.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.5.0`.

## Upgrading

A database migration (SQLite and PostgreSQL) adds the id of the last import; it runs automatically at startup. No settings changes. Without single sign-on the new endpoints answer 404, like the other suite endpoints.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.5.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
