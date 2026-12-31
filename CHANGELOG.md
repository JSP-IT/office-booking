# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- MailKit, which sends the email notifications, is updated from 5.1.1 to 5.2.0.
- A booking made from the coming Customer Management, Project Management or Invoicing tells the app by its name in the
  language of the page.

## [0.8.1] - 2026-12-26

### Fixed

- When a person opened the dashboard of Business Suite for the very first time, the dashboard could show an error for Office Booking, because several requests
  tried to add the same new user at once. Now one of them adds the user and the others use it.

## [0.8.0] - 2026-12-26

### Security

- **Signing out of Business Suite signs out here too.** Before, the app stayed signed in until its own session
  expired, so on a shared computer the next person got in. Now the sign-in service tells the app when a person signs out
  in the suite or in another app of it, or when an administrator ends their sessions there. The sessions of that browser end at
  once, and a page that is open within a minute. Other browsers, and sessions that started with a password, go on. The
  client at the sign-in service needs the new back-channel logout address; see the README.

### Added

- **Isolated mode**: with `ISOLATED_MODE=true` the app opens no outbound connections at all. It wins over the other
  settings: single sign-on, the suite features and email are off, and people sign in with the app's own passwords. The log names the settings that are
  ignored, and administrators see a badge on every page and the reason in the settings. If everybody has used single
  sign-on, the setup page gives an administrator a password with a code from the server's log.

### Changed

- The link back to Business Suite is always first in the header, also on a phone, and no longer in the menu. It
  always says **Business Suite**, the name the suite and its apps now use for it everywhere. On a phone it
  is on a row of its own above the app's name.
- In Finnish, this app and the others of Business Suite are called by their Finnish names everywhere, as here
  *Tilavaraus*. Earlier some names were in English, such as the app a booking was made in. The sender of the emails is
  also called *Tilavaraus* for those who use Finnish, unless `Email__FromName` sets a name.
- The header fits the screen at every width: the menu is behind the menu button until all of it fits on one row.
- "Today" on the suite's dashboard shows your bookings that have not ended, the same ones as *My bookings* and the
  dashboard's number of today's bookings. Before, a booking that was already over stayed in "Today" until the evening.

### Fixed

- **The app follows the language chosen in Business Suite**, and the suite follows the language chosen in the app. An
  app opened from the suite's dashboard shows its first page in the language of the dashboard, a page opened from a
  bookmark or an email changes to it, and FI/EN here changes the language of the whole suite. The choice is saved for you,
  so emails follow it too. A page on which you have already typed something is not loaded again: the next page is in the
  new language.
- After changing the password in a session that came from single sign-on, signing out ends the session at the sign-in
  service too.
- The opening hours page and your account page fit the screen of a phone and no longer scroll sideways. On a phone the
  opening hours of a day take two lines.
- On a phone the choices **Desks** and **Shared resources** of *Find a space* were cut away and could not be pressed, and
  the date was on top of the start time.

## [0.7.3] - 2026-12-26

### Changed

- The example data that JSP-IT Business Suite adds is now that of the example company the suite's apps share: its
  people are the same as in the other apps.

## [0.7.2] - 2026-12-25

### Security

- A sign-in link whose return address had a tab after the first slash could send the person to another site after signing in, because browsers leave the tab out. Return addresses with control characters now lead to the start page.

## [0.7.1] - 2026-12-13

A bug fix for signing out with single sign-on.

### Fixed

- After a change of language, signing out did not end the session at the single sign-on provider: the new session
  cookie of the language change lost the ID token, so the provider was not given an `id_token_hint` and the person
  stayed signed in to the suite. The language change now keeps the session's ID token, like its other tokens.

## [0.7.0] - 2026-12-13

The JSP-IT Business Suite's bell and the suite administrators' messages in the top bar, and a notification to the
dashboard when someone else cancels your booking.

### Added

- Notifications endpoint of the suite (integration contract 1): `GET /api/suite/notifications?since=...` answers the
  dashboard's bell and notification panel with the person's own bookings that someone else cancelled, such as an
  administrator on the booking's page or by closing a resource for a period (kind `booking_cancelled_by_other`, id
  `booking:<id>:cancelled`, at the time of the cancellation), newest first, at most 100, in Finnish or English.
  `since` is an RFC 3339 time (30 days back without it); anything else gives 400. Tokens, roles and errors are as for
  the summary.
- The suite bar: with single sign-on and `SUITE_URL`, a bell next to the link back to the dashboard shows the
  person's number of unread notifications in the suite and leads to the dashboard's notification panel, and the
  suite administrators' messages appear as banners under the top bar, with the severity in words, a "Read more" link
  and *Dismiss*. Both are accessible (the number in words for screen readers, a polite announcement when it grows,
  focus back to the page after dismissing) and follow the light and dark theme.
- The application's server calls the dashboard (`GET /api/suite-bar` and the dismissal) with the person's own
  access token, waits at most 3 seconds and keeps the answer for a minute; the page refreshes it every 5 minutes
  while it is visible. Its own `GET /suite-bar` and `POST /suite-bar/messages/{id}/dismiss` (with the antiforgery
  token) answer the same with the session cookie. The answer is checked: anything unexpected, a dashboard that is down
  or slow, or a session without tokens gives no bell and no banner, and the page works as before.
- A new optional setting `SUITE_INTERNAL_URL`: the dashboard's address for these calls (for example
  `http://portal:8080` in the suite's container network); `SUITE_URL` without it.

### Changed

- With single sign-on and `SUITE_URL`, a session keeps the person's access and refresh tokens in the server's
  memory (never in the browser or the logs); the session cookie names them only with a random id. A token that
  expires within 30 seconds is refreshed first, once per session at a time; signing out, or a session that ends
  because the account changed, discards them. A change of language or password keeps them.

## [0.6.0] - 2026-12-12

Other JSP-IT Business Suite apps book rooms and desks for the signed-in person.

### Added

- Booking endpoints of the suite (integration contract 1): `GET /api/suite/bookings/availability` lists the
  resources with whether each can be booked for a time (`start` and `end`) or a whole working day (`date`), and why
  not; `POST /api/suite/bookings` books one for the person behind the access token; `GET`, `PUT` and `DELETE
  /api/suite/bookings/{id}` read, change and cancel it. Meeting Minutes uses them to book a room for a meeting and
  Employee Onboarding a desk or room for a newcomer's first days.
- The bookings follow exactly the rules of the app's own pages (15-minute steps, opening hours, unavailable periods,
  capacity, longest booking, booking horizon, no overlaps) and are always the person's own: nobody books for someone
  else through the endpoints. An `Idempotency-Key` returns the booking made earlier instead of booking twice, and
  `If-Match` refuses a stale change. Errors are `{"error", "message"}` with a `reason` for a time that cannot be
  booked, in Finnish or English.
- A booking made from another app shows where it came from on its page, with a link, and in the personal data
  export.
- The suite export and import keep the source and the Idempotency-Key of such bookings, and `urlRewrites` now
  change the source addresses.

### Changed

- MailKit, which sends the email notifications, is updated from 5.0.0 to 5.1.0.

### Fixed

- With PostgreSQL, simultaneous requests for the same time could end in an error page instead of "already booked":
  the database can end one of them as a deadlock on the overlap constraint. Creating and changing bookings now runs
  the transaction again after a deadlock or a serialization failure, and the checks then answer that the time is
  taken.

## [0.5.3] - 2026-12-11

A security update.

### Security

- The `Microsoft.Bcl.Cryptography` package that MailKit brings in is pinned to 10.0.16: 10.0.2 has a denial of
  service vulnerability ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg),
  CVE-2026-128145). The container images and the downloadable packages include the .NET 10.0.16 runtime, which
  also fixes it and [GHSA-rqwp-67g9-2w53](https://github.com/advisories/GHSA-rqwp-67g9-2w53) (CVE-2026-136568).

## [0.5.2] - 2026-12-09

Light and dark, like the JSP-IT Business Suite dashboard.

### Added

- Dark theme: follows the device's light or dark setting. Every page, the calendars (day, week and month views),
  the availability colours, forms, dialogs, the sign-in and error pages turn dark with the system setting; form
  controls and scrollbars follow too. Printed pages stay light.

### Changed

- The grey secondary text of the light theme is slightly darker, so that it meets the WCAG AA contrast ratio.

## [0.5.1] - 2026-12-08

The first published release with the suite export and import of 0.5.0, whose release build failed.

### Fixed

- The build pins the .NET SDK to the exact version in `global.json` (also the SDK image in the `Dockerfile`): a
  newer SDK on the build machine changed an implicit package and broke the locked package restore.

## [0.5.0] - 2026-12-08

Moving to another JSP-IT Business Suite installation. Not published: the release build failed (see 0.5.1).

### Added

- `GET /api/suite/export`: the whole export document of the application (`office-booking-suite-export`, version 1)
  for the suite: settings, opening hours, equipment, resources, recurring series, bookings and unavailable periods
  with their original ids, and the users they refer to. No demo data, passwords, security stamps, calendar feed
  tokens or single sign-on subjects.
- `GET` and `POST /api/suite/import`: whether the application is empty, and the import of an export document into
  an empty application in one transaction. The whole document is checked first; demo data is removed, settings and
  opening hours are replaced, records keep their ids, and people are matched by email address or created without a
  password, to be linked at their first single sign-on. The import sends no email. The last import's id is stored
  (a migration for SQLite and PostgreSQL).

## [0.4.1] - 2026-12-08

### Changed

- The suite is now called JSP-IT Business Suite: in the sign-in texts, the link back to the suite and the documentation.

## [0.4.0] - 2026-12-08

Demo data and the agenda for JSP Business Suite.

### Added

- `GET`, `POST` and `DELETE /api/suite/demo`: adds and removes marked, removable demo data for JSP Business Suite.
- `GET /api/suite/agenda`: the person's agenda items for a range of days, with the same ids as in the feed.

## [0.3.0] - 2026-12-07

The JSP Business Suite dashboard feed.

### Added

- `GET /api/suite/feed`: the day's items and today's activity for the JSP Business Suite dashboard feed.
- The feed shows the person's own bookings of the day, with their times and resources, and the person's bookings
  that an administrator cancelled during the day. Employees and administrators alike get only their own bookings.

## [0.2.1] - 2026-12-06

Signing in from JSP Business Suite without a click.

### Changed

- With single sign-on on and password sign-in off (`AUTH_LOCAL_LOGIN=false`), the sign-in page goes straight to
  single sign-on, so a person already signed in to JSP Business Suite gets in without a click. After signing out
  the page stays, with a notice; it also stays when it already did this within the last minute.

## [0.2.0] - 2026-12-06

Single sign-on and JSP Business Suite integration.

### Added

- Single sign-on with any OpenID Connect provider (`OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET`,
  `PUBLIC_URL` or `Email__AppUrl`): the authorization code flow with PKCE, a single sign-on button on the sign-in
  page and sign-out at the provider. People are linked to users by the provider's subject or by a verified email
  address, or created at their first sign-in, and get their role (`employee` or `admin`) from the provider's
  client roles.
- `AUTH_LOCAL_LOGIN=false` for single sign-on only: no password sign-in, first-run setup, password changes or
  adding users in the application.
- `GET /api/suite/summary` for the JSP Business Suite dashboard: the person's own bookings today and in the next
  7 days, and the resources free right now.
- `SUITE_URL` shows a link back to the suite dashboard.
- `Security__TrustedNetworks`: trusted reverse proxies by address range (CIDR), for example a container network.
- Container images for `linux/amd64` and `linux/arm64` on GitHub Container Registry
  (`ghcr.io/jsp-it/office-booking`).

### Changed

- The users table gets a column for the single sign-on subject (migration `SingleSignOn` for SQLite and
  PostgreSQL, applied automatically).
- With single sign-on on, the session cookie is `SameSite=Lax` instead of `Strict`, so that the session started by
  the provider's redirect reaches the first page.
- The Docker image is built on the build machine for every architecture, without emulation.

## [0.1.0] - 2026-12-05

First release.

### Added

- Resources: meeting rooms, desks and shared resources with a capacity, location, description, equipment and an
  optional longest booking time. Resources can be taken out of use without losing their bookings.
- Find a space: availability of every resource for a chosen date, time and number of people, with filters for
  type, equipment and name, a day bar of free and booked times, and the next free time of busy resources.
- Bookings: create, change and cancel with a short form that checks the time while typing. Optional notes, number
  of attendees and private bookings. Administrators can book for other users.
- Calendars: a day view of all resources, a week view of one resource and a month overview, with free, own, booked
  and unavailable times, live updates and booking by clicking a free slot.
- Recurring bookings: every open day or weekly on chosen weekdays (every 1–4 weeks) up to a date, at most 100
  dates, with a preview of every date and the option to skip dates that cannot be booked. Cancel one booking or the
  rest of the series.
- Booking rules enforced on the server: 15-minute steps, opening hours, unavailable periods, capacity, longest
  booking time, the booking window (default 180 days ahead) and no overlaps.
- Double-booking protection in the database: a PostgreSQL exclusion constraint and SQLite triggers, tested with
  simultaneous requests.
- Time zones: one office time zone (default Europe/Helsinki); times are stored in UTC, and daylight-saving gaps and
  repeated hours are handled explicitly.
- Opening hours per weekday and unavailable periods for the whole office or one resource, with a preview of the
  affected bookings and the option to cancel them.
- iCalendar: download one booking or all own bookings as `.ics`, a personal calendar subscription address, and the
  bookings of a resource for administrators.
- Optional email confirmations through your own SMTP server, with a calendar attachment; each user can turn them
  off.
- Users and roles: employee and administrator, first-run setup of the administrator, password change, account
  lockout after repeated failed sign-ins, and immediate sign-out when a role changes or an account is deactivated.
- Privacy: private bookings, optional hiding of organizer names, automatic deletion of old bookings after a
  retention period (default 365 days), and JSON export of a user's data.
- Finnish and English user interface, formats and emails.
- Docker image (chiseled, non-root, health check) and Compose files for SQLite and PostgreSQL; self-contained
  release packages for Linux, Windows and macOS.
- Sample data with ten resources, five users and bookings around the current week.

[Unreleased]: https://github.com/JSP-IT/office-booking/compare/v0.8.1...HEAD
[0.8.1]: https://github.com/JSP-IT/office-booking/compare/v0.8.0...v0.8.1
[0.8.0]: https://github.com/JSP-IT/office-booking/compare/v0.7.3...v0.8.0
[0.7.3]: https://github.com/JSP-IT/office-booking/compare/v0.7.2...v0.7.3
[0.7.2]: https://github.com/JSP-IT/office-booking/compare/v0.7.1...v0.7.2
[0.7.1]: https://github.com/JSP-IT/office-booking/compare/v0.7.0...v0.7.1
[0.7.0]: https://github.com/JSP-IT/office-booking/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/JSP-IT/office-booking/compare/v0.5.3...v0.6.0
[0.5.3]: https://github.com/JSP-IT/office-booking/compare/v0.5.2...v0.5.3
[0.5.2]: https://github.com/JSP-IT/office-booking/compare/v0.5.1...v0.5.2
[0.5.1]: https://github.com/JSP-IT/office-booking/compare/v0.5.0...v0.5.1
[0.5.0]: https://github.com/JSP-IT/office-booking/compare/v0.4.1...v0.5.0
[0.4.1]: https://github.com/JSP-IT/office-booking/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/JSP-IT/office-booking/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/JSP-IT/office-booking/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/JSP-IT/office-booking/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/JSP-IT/office-booking/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/JSP-IT/office-booking/releases/tag/v0.1.0
