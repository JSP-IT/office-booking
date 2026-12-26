# Office Booking

[![CI](https://github.com/JSP-IT/office-booking/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/JSP-IT/office-booking/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/JSP-IT/office-booking)](https://github.com/JSP-IT/office-booking/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)
![Blazor](https://img.shields.io/badge/Blazor-Server-512bd4)

> **Part of [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite)**: JSP-IT business apps as one self-hosted suite, with single sign-on, a shared dashboard and one Docker Compose setup. Office Booking also works on its own, as described below.

A self-hosted **booking system for meeting rooms, desks and shared resources** (a company car, a projector, a
parking space) for small and medium-sized businesses. Employees **find a free space** for a time and a number of
people and **book it in one click**, see availability in **day, week and month calendars**, make **recurring
bookings**, and add their bookings to Outlook, Google Calendar or Apple Calendar. Administrators manage resources,
equipment, opening hours, holidays and maintenance breaks. Finnish and English. In Finnish the app is called
*Tilavaraus*.

Runs on your own server with SQLite or PostgreSQL. No paid services, external APIs or telemetry; email
confirmations are optional and use your own SMTP server.

![Find a space: resources with availability for the chosen time, a day bar of free and booked times, and the user's next bookings](docs/screenshots/find.png)

> **Status: v0.7.3** (example data). Single sign-on (OpenID Connect) and [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) integration: the suite dashboard shows each person's numbers, their bookings of the day and their agenda, can add and remove demo data, and exports all the booking data to import it into another installation; other suite apps, such as Meeting Minutes and Employee Onboarding, see which rooms and desks are free and book them for the signed-in person. New in 0.7.0: the suite's bell and the administrators' messages in the top bar, and a notification to the dashboard when someone else cancels your booking; 0.7.1 fixes signing out of single sign-on after a change of language. See the [changelog](CHANGELOG.md).

## Contents

- [Features](#features)
- [Screenshots](#screenshots)
- [Quick start](#quick-start)
- [Booking examples](#booking-examples)
- [Operating Modes and Deployment Options](#operating-modes-and-deployment-options)
- [Integrations with other JSP-IT applications](#integrations-with-other-jsp-it-applications)
- [Configuring resources](#configuring-resources)
- [Roles](#roles)
- [How double bookings are prevented](#how-double-bookings-are-prevented)
- [Time zones and daylight saving time](#time-zones-and-daylight-saving-time)
- [Calendar integration](#calendar-integration)
- [Configuration](#configuration)
- [Single sign-on and JSP-IT Business Suite](#single-sign-on-and-jsp-it-business-suite)
- [Privacy](#privacy)
- [Security](#security)
- [Backup and restore](#backup-and-restore)
- [Architecture](#architecture)
- [Development](#development)
- [License](#license)

## Features

- **Resources:** meeting rooms, desks and shared resources, each with a capacity, a location, a description, the
  equipment it has (display, video conferencing, docking station, …) and an optional longest booking time. A
  resource can be taken out of use without losing its bookings.
- **Find a space:** choose a date, a time and the number of people, filter by type, equipment or name, and see at
  once which resources are free. Busy resources show when they become free next, with a button to book that time.
- **Booking with minimal interaction:** one click on a free resource or a free calendar slot opens a short form
  with the time and a title already filled in. The form checks the time while you type.
- **Calendars:** a day view with one column per resource, a week view of one resource, and a month overview. Free,
  own, booked and unavailable times have their own colours. Calendars update live when someone else books.
- **Recurring bookings:** every open day, or weekly on chosen weekdays (every 1–4 weeks), up to a date. A preview
  shows every date and whether it can be booked; dates with a conflict can be skipped. Cancel one booking of a
  series or the rest of it.
- **Rules that are always enforced:** bookings in 15-minute steps, within opening hours, not in the past, not too
  far ahead, not over the capacity or the longest booking time, and never on top of another booking or an
  unavailable period.
- **Opening hours and unavailable periods:** weekly opening hours, and periods when the whole office or one
  resource cannot be booked (public holidays, maintenance). Adding a period shows the bookings it affects and can
  cancel them and notify the organizers.
- **Calendar integration:** download one booking or all your bookings as an `.ics` file, or subscribe to a personal
  calendar feed. Optional email confirmations with a calendar attachment.
- **Roles:** employees book for themselves; administrators manage resources, opening hours, users and settings, and
  can change or cancel any booking or book for someone else.
- **Privacy:** private bookings show only "Booked" to others, organizer names can be hidden, old bookings are
  deleted automatically, and each person's data can be exported as JSON.
- **Single sign-on:** optional sign-in through an OpenID Connect provider such as Keycloak, and a summary, a daily
  feed, an agenda, removable demo data and an export and import of all the data for the
  [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) dashboard, booking endpoints with which
  other suite apps book rooms and desks for the signed-in person, notifications for the suite's bell, and the bell
  and the suite administrators' messages in the top bar.
- **Finnish and English** user interface, date formats and emails; each user chooses their language.
- **Responsive:** works on phones, tablets and desktops; keyboard and screen reader friendly.
- **Light and dark:** follows the device's light or dark setting; printed pages stay light.

## Screenshots

| | |
| --- | --- |
| ![Day view: one column per resource with bookings, free slots and a maintenance break](docs/screenshots/calendar-day.png) | ![Week view of one meeting room with a weekly team meeting](docs/screenshots/calendar-week.png) |
| **Day view** of all resources | **Week view** of one room |
| ![Booking form with a weekly recurrence and the preview of every date](docs/screenshots/booking-recurring.png) | ![Month view with the number of bookings per day](docs/screenshots/calendar-month.png) |
| **Recurring booking** with a preview | **Month view** |
| ![My bookings: upcoming bookings with export and subscription links](docs/screenshots/my-bookings.png) | ![Administration: unavailable periods and opening hours](docs/screenshots/admin-schedule.png) |
| **My bookings** | **Opening hours and unavailable periods** |
| ![Resources and equipment administration](docs/screenshots/admin-resources.png) | ![Finnish user interface: day view](docs/screenshots/calendar-day-fi.png) |
| **Resources** (administrator) | **Finnish** user interface |

<img src="docs/screenshots/mobile-find.png" alt="Find a space on a phone" width="300">

## Quick start

### Docker (recommended)

```bash
git clone https://github.com/JSP-IT/office-booking.git
cd office-booking
docker compose up -d
```

Open http://localhost:8080. On the first visit the application asks you to create the administrator account. Then
add your resources under **Administration → Resources** and the people under **Users**.

The database (`office-booking.db`) and the keys that protect the sign-in cookies are stored in the `data` volume.
The container runs as a non-root user in a minimal image without a shell, and has a health check.

Ready-made images for `linux/amd64` and `linux/arm64` are published with each release as
`ghcr.io/jsp-it/office-booking:<version>` (for example `0.7.3`, or `0.7` for the latest 0.7 release).

To use PostgreSQL instead of SQLite:

```bash
POSTGRES_PASSWORD=change-me docker compose -f compose.yaml -f compose.postgres.yaml up -d
```

### Sample data

To try the application with fictional data, start it with `SAMPLE_DATA=true`:

```bash
SAMPLE_DATA=true DEFAULT_LANGUAGE=en docker compose up -d
```

This adds ten resources (four meeting rooms, four desks and a company van), equipment, five users and bookings
around the current week, including a weekly team meeting, a private booking, a maintenance break and the Christmas
holidays. Sign in as `admin@example.com` (administrator) or `employee@example.com` (employee) with the password
`demo-password`. The sample data is added only to an empty database; never enable it in production.

### From a release

Every [release](https://github.com/JSP-IT/office-booking/releases) has self-contained packages for Linux (x64 and
Arm64), Windows (x64) and macOS (Apple silicon). They include the .NET runtime, so nothing else needs to be
installed. Check the download against `SHA256SUMS`, unpack it and run:

```bash
./OfficeBooking --urls http://0.0.0.0:8080       # Windows: OfficeBooking.exe --urls http://0.0.0.0:8080
```

The SQLite database is created in the working directory. Put the application behind a reverse proxy (Caddy, nginx,
IIS) that terminates HTTPS, and see [Configuration](#configuration). On Linux, the system ICU library (`libicu`) is
needed for the Finnish formats; it is installed on most distributions.

### From source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download), the version in `global.json`.

```bash
dotnet run --project src/OfficeBooking        # http://localhost:5280, with sample data in Development
```

## Booking examples

**Book a meeting room for a meeting now.** On **Find a space**, the next free quarter hour is already selected.
Enter the number of people, for example 6, and tick *Video conferencing*. Rooms that are too small or lack the
equipment disappear; free rooms are shown first. Click **Book 10:15–11:15** on a room, type a title and press
**Book**. The confirmation links to *My bookings*.

**Book a desk for tomorrow.** Change the date, choose 08:00–16:00 and the *Desks* filter. Each card shows a bar of
the day's free and booked times. Click **Book** on a free desk; the title "Desk" is filled in for you.

**A weekly team meeting.** In the **Calendar**, open the week view of the room and click Monday 09:00. In the form,
set the end time, choose **Repeat → Weekly**, keep Monday selected and choose an end date. The preview lists every
date: if one is already booked, tick *Book the free dates and skip the others*, or choose another time. The series
keeps its local time (09:00) also after the daylight-saving change.

**Cancel or change a booking.** In **My bookings** (or by clicking your booking in the calendar) choose **Edit**.
Change the time or the room and save, or **Cancel booking**. For a recurring booking you can cancel only this date
or this and the following ones.

**The office is closed on a holiday.** As an administrator, open **Opening hours**, add an unavailable period for
the whole office with the reason "Public holiday", and press **Show affected bookings**. Tick *Cancel the upcoming
bookings and notify the organizers* if the bookings should not stay.

## Operating Modes and Deployment Options

Office Booking works on its own: it needs no other JSP-IT application, no single sign-on and no service on the
internet. By default it runs as a server with its own user accounts.

| Mode | Support | In this app |
| --- | --- | --- |
| Standalone | Supported | The default. Resources, bookings, users and settings are all in this one application. |
| Server | Supported | The only way it runs. Everyone in the office books in the same installation at the same time, and the database refuses double bookings. |
| Local | Not supported | Bookings are never kept in the browser. On one's own computer it still runs as a server. |
| Offline | Not supported | A page needs a live connection to the server: a booking made without it could not know whether the room is free. |
| Isolated | Supported **from the next release** | `ISOLATED_MODE=true`: no connection leaves the application. Single sign-on, the suite features and email are off; booking, calendars and `.ics` files work as usual. |
| Headless | Not supported | There is no command-line tool; people book in the browser. |
| Suite-integrated | Supported | Single sign-on, the dashboard's views and bell, and bookings from Meeting Minutes and Employee Onboarding. |

| | |
| --- | --- |
| Needs a server | Yes: a container, or a package for Linux, Windows or macOS |
| Internet | Not needed to run; only for downloading the application, or when you set a provider or mail server that is there |
| Local network | Browsers must reach the server; the server must reach the provider, the dashboard and the mail server only when they are set |
| Sign-in | Own accounts with a password, [single sign-on](#single-sign-on-and-jsp-it-business-suite), or both |
| Where the data is | SQLite file `/data/office-booking.db` in the `data` volume, or your PostgreSQL database |
| Data this app owns | Rooms, desks and shared resources, opening hours, unavailable periods, and bookings |
| Synchronization | None. A calendar program can subscribe to your bookings, but changes made there do not come back |
| Backup and restore | [Copy the volume or use `pg_dump`](#backup-and-restore) |

### When something is not available

| Away | What happens |
| --- | --- |
| The application's server | Nobody can use the application: the server draws the pages. A browser that loses the connection says so and tries to connect again; what was typed but not saved can be lost. |
| The single sign-on provider | Nobody can start a new single sign-on session. Sessions that are open go on, and password sign-in works unless `AUTH_LOCAL_LOGIN=false`. |
| The suite's dashboard | No bell and no administrators' messages, and the link to the dashboard does not open. Everything else works. |
| The mail server | The booking is made as usual; its confirmation is not sent and not tried again. The log has the booking's id. |
| Meeting Minutes or Employee Onboarding | Nothing changes here: a booking made from them stays, with its link. |

### Examples

**Alone, in one office.** `docker compose up -d`, create the administrator, add the rooms and people. That is all; add
[email settings](#configuration) if you want confirmations.

**In JSP-IT Business Suite.** The suite's Compose file sets everything. With your own provider, put the settings in a
`compose.override.yaml` next to `compose.yaml`, which Docker Compose reads by itself:

```yaml
services:
  app:
    environment:
      PUBLIC_URL: https://booking.example.com
      OIDC_ISSUER: https://auth.example.com/realms/jsp-suite
      OIDC_CLIENT_SECRET: ${OIDC_CLIENT_SECRET}
      SUITE_URL: https://suite.example.com
```

**Isolated: no connections out, also when settings are left behind.**

```bash
ISOLATED_MODE=true docker compose up -d
```


The log names the settings that are ignored, never their values. Administrators see the badge *Isolated* on every page
and the reason in the settings. People sign in with the application's own passwords, also when
`AUTH_LOCAL_LOGIN=false`. If everybody has used single sign-on and no administrator has a password, the sign-in page
leads to the setup page, which asks for a code from the server's log (`docker compose logs app`). Give the administrator's
email address there: the person gets a password, keeps their data, and can give the others a password under **Users**.
The code changes at every start, and the page closes when an administrator can sign in.

**Limitations.** One organisation per installation. The application reads and writes no calendar on another server.
Emails that wait in memory are lost when the server restarts. Isolated mode is about the server's own connections: a
person can still open a link that leads elsewhere, and calendar programs can still fetch the subscription address. How
the modes work in the whole suite: [Operating modes](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/operating-modes.md).

## Integrations with other JSP-IT applications

Every integration is optional, and Office Booking works fully without them.

| Application | Integration | Data exchanged | Requirements |
| --- | --- | --- | --- |
| [Meeting Minutes](https://github.com/JSP-IT/meeting-minutes) | Books a room for a meeting | In: the time, title, number of people and a link to the meeting. Out: free rooms, and the booking's id, state and link | Single sign-on here; `SUITE_BOOKING_URL` in Meeting Minutes |
| [Employee Onboarding](https://github.com/JSP-IT/employee-onboarding) | Books a desk or room for a newcomer | In: the time, title and a link to the plan. Out: free desks and rooms, and the booking's id, state and link | Single sign-on here; `SUITE_BOOKING_URL` in Employee Onboarding |
| [Business Calendar](https://github.com/JSP-IT/business-calendar), Meeting Minutes | Shows the person's bookings among other dates | Out: the person's own bookings of a range of days | Single sign-on here; `SUITE_AGENDA_URLS` in the other app |
| [Dashboard of the suite](https://github.com/JSP-IT/jsp-business-suite) | Summary, "Today", bell, example data, moving to another installation | Out: the person's numbers, bookings and notifications, and an administrator's export. In: example data and an import | Single sign-on and `PUBLIC_URL` here |
| Dashboard of the suite | Bell and administrators' messages in the top bar | In: the number of unread notifications and the messages. Out: a dismissed message | Single sign-on and `SUITE_URL` here |
| Any calendar program | `.ics` files and a subscription | Out: bookings. Nothing comes back | None |

- **A room for a meeting.** The secretary writes the invitation in Meeting Minutes for Thursday 13:00–14:00 with eight
  people, sees there which rooms are free and picks one. The booking appears here under the secretary's name with a
  link to the meeting. If somebody took the room a moment earlier, Meeting Minutes says so and nothing is booked.
- **A desk for the first day.** From a newcomer's plan in Employee Onboarding, the supervisor books a desk for the
  morning. The booking is the supervisor's own and shows which plan it came from.
- **One view of the week.** Business Calendar shows a person's room bookings next to contract and checklist dates. It
  only reads them; a booking is changed here.

**Setting up.** Here you set [single sign-on](#single-sign-on-and-jsp-it-business-suite) and `PUBLIC_URL`; the calling
application has the address of this one. In JSP-IT Business Suite both are done for you.

**Sign-in and roles.** The other application calls with the signed-in person's own access token. The person needs the
role `employee` or `admin` here, sees only what they see here, and books only for themselves, by the same
[rules](#booking-from-other-suite-apps) as on these pages.

**Who owns the data.** Bookings and resources belong to Office Booking, and the meeting or plan to the application it
was made in. Each keeps only a link to the other. There is no shared database and no two-way synchronization.

**When the other end is away or isolated.** Office Booking never calls Meeting Minutes, Employee Onboarding or Business
Calendar. If this application is away, isolated or without single sign-on, they say that they cannot reach it, and the
rest of their work goes on. A repeated request with the same key gives the same booking, never a second one.

**Limitations.** A change made here is not sent to the other application; it sees the change when it asks next. Who
uses whom in the whole suite: [App connections](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/app-connections.md).

## Configuring resources

Under **Administration → Resources**:

| Field | Meaning |
| --- | --- |
| Name | Unique name shown everywhere, for example "Meeting room Spruce" or "Desk A1". |
| Type | Meeting room, desk or shared resource. Used for filtering and the default booking title. |
| Location | Free text, for example "2nd floor". Shown on the cards and in calendar files. |
| Capacity | How many people fit (1–1000). Searches for more people hide the resource; bookings with more attendees are rejected. |
| Longest booking | Optional limit, for example 2 hours for a quiet room or 8 hours for a company car. |
| Equipment | Equipment items the resource has. Add new items in the *Equipment* box on the resources page. |
| Can be booked | Untick to take the resource out of use: it disappears from searches but keeps its bookings. |

A resource that has never been booked can be deleted. Opening hours apply to all resources; use an unavailable
period for one resource (maintenance, renovation). Under **Settings** you choose the organization name, the time
zone, how many days ahead bookings can be made (default 180), how long past bookings are kept (default 365 days)
and whether everyone sees who booked a resource.

## Roles

| | Employee | Administrator |
| --- | --- | --- |
| Find resources, see calendars and availability | ✓ | ✓ |
| Book, change and cancel own bookings | ✓ | ✓ |
| See titles and organizers of others' bookings | Titles of non-private bookings; names if enabled in settings | ✓ |
| Change or cancel others' bookings, book for someone else | | ✓ |
| Manage resources, equipment, opening hours and unavailable periods | | ✓ |
| Manage users, export a user's data, change settings | | ✓ |

The rules are checked on the server for every action, not only hidden in the user interface. An administrator
cannot remove their own administrator rights, and the last active administrator cannot be removed. Changing a
user's role or deactivating them signs them out immediately. With single sign-on, the provider decides the roles;
see [below](#single-sign-on-and-jsp-it-business-suite).

## How double bookings are prevented

Every booking is checked by the booking service (opening hours, unavailable periods, capacity, overlap) inside a
database transaction. In addition, the **database itself** rejects two active bookings of the same resource that
overlap, so two people pressing **Book** at the same moment can never both get the room:

- **PostgreSQL:** an exclusion constraint
  `EXCLUDE USING gist ("ResourceId" WITH =, tstzrange("StartUtc", "EndUtc", '[)') WITH &&) WHERE ("Status" = 0)`.
- **SQLite:** triggers that abort an insert or update that would overlap an active booking; writes are serialized
  with `BEGIN IMMEDIATE` transactions.

The loser of such a race sees "Already booked" and can pick another time. The tests run parallel booking requests
for the same time on both databases and check that exactly one succeeds. Bookings are half-open intervals, so a
booking ending at 10:00 and another starting at 10:00 do not conflict. Cancelled bookings free their time.

## Time zones and daylight saving time

The office has one time zone (default `Europe/Helsinki`, changeable in Settings). Times are entered and shown in
that zone and stored in UTC. Daylight-saving changes are handled explicitly:

- A time that does not exist (03:00–03:59 on the last Sunday of March in Finland) is rejected for a single booking.
  In a recurring series it moves forward by an hour, as in RFC 5545.
- A time that happens twice (03:00–03:59 on the last Sunday of October) means its first occurrence.
- A recurring booking keeps its local time: a weekly 09:00 meeting is at 09:00 both before and after the change.
- Calendar files use UTC times, so calendar programs show them correctly in any zone.

## Calendar integration

- **One booking:** *Add to calendar* on the booking page downloads an `.ics` file.
- **All bookings:** *My bookings → Download as .ics*.
- **Subscription:** *My account → Calendar subscription* creates a secret address
  (`https://your-server/feed/<token>.ics`) that Outlook, Google Calendar and Apple Calendar can subscribe to. It
  shows your bookings from the last 30 days onwards, including cancellations. Anyone who knows the address can see
  your bookings: create a new address if it leaks, or turn it off.
- **Administrators** can download the bookings of a resource.
- **Email confirmations** (optional, see below) include the booking as an `.ics` attachment, so the booking appears
  in the organizer's calendar and is updated or removed when it changes or is cancelled. Each user can turn them
  off in *My account*.

## Configuration

Settings come from `appsettings.json` or environment variables (`__` separates the levels, for example
`ConnectionStrings__Default`). The Compose file maps the most common ones to short variable names.

| Setting | Default | Meaning |
| --- | --- | --- |
| `Database__Provider` | `sqlite` | `sqlite` or `postgres`. |
| `ConnectionStrings__Default` | `Data Source=office-booking.db` | SQLite file, or a PostgreSQL connection string such as `Host=db;Database=office_booking;Username=…;Password=…`. |
| `Database__Migrate` | `true` | Apply database migrations at startup. |
| `App__DefaultLanguage` | `fi` | Language before sign-in and for new users: `fi` or `en`. |
| `Seed__SampleData` | `false` | Add the fictional sample data to an empty database. |
| `Security__SecureCookies` | `false` | Set to `true` when the application is served over HTTPS. |
| `Security__SessionMinutes` | `480` | Sign-in session length (sliding). |
| `Security__SignInAttemptsPerMinute` | `10` | Sign-in and setup form posts allowed per minute from one IP address. |
| `Security__TrustedProxies` | | Comma-separated IP addresses of reverse proxies whose `X-Forwarded-For` and `X-Forwarded-Proto` are trusted. |
| `Security__TrustedNetworks` | | Comma-separated address ranges (CIDR) of trusted reverse proxies, for example `172.16.0.0/12` for a container network. Also as a list: `Security__TrustedNetworks__0=172.16.0.0/12`. An entry that is not a range stops the start. |
| `DataProtection__KeysPath` | (`/data/keys` in Docker) | Where the keys that protect the cookies are kept. Must persist across restarts. |
| `Email__Host`, `Email__Port` | , `587` | SMTP server. Email is off while `Host` or `From` is empty. |
| `Email__Security` | `Auto` | `Auto`, `StartTls`, `SslOnConnect` or `None`. |
| `Email__Username`, `Email__Password` | | SMTP credentials, if the server needs them. |
| `Email__From`, `Email__FromName` | | Sender of the confirmations. Without a name it is *Office Booking*, or *Tilavaraus* for those who use Finnish. |
| `Email__AppUrl` | | Public address of the application, used for links in emails, and for single sign-on unless `PUBLIC_URL` is set. |
| `PUBLIC_URL` | (`Email__AppUrl`) | The address people use, for example `https://booking.example.com`. Needed with `OIDC_ISSUER`: the sign-in redirect address and the summary links are built from it. |
| `ISOLATED_MODE` | `false` | `true`: the application opens no outbound connections at all, whatever the other settings say (single sign-on, the suite features and email are off). Any other value than `true` or `false` stops the start. See [Operating Modes](#operating-modes-and-deployment-options). |
| `OIDC_ISSUER` | | Single sign-on provider, for example `https://auth.example.com/realms/jsp-suite`. Turns single sign-on on; needs `PUBLIC_URL` (or `Email__AppUrl`). See [Single sign-on](#single-sign-on-and-jsp-it-business-suite). |
| `OIDC_CLIENT_ID` | `office-booking` | The application's client id at the provider. |
| `OIDC_CLIENT_SECRET` | | The client secret (or `OIDC_CLIENT_SECRET_FILE`, a file that holds it). |
| `OIDC_PROVIDER_NAME` | | Name on the sign-in button, for example `Business Suite`. |
| `AUTH_LOCAL_LOGIN` | `true` | `false` turns off password sign-in, the setup page, password changes and adding users when single sign-on is on. |
| `SUITE_URL` | | Address of the JSP-IT Business Suite dashboard, linked first in the header at every screen width. With single sign-on also the bell and the administrators' messages (see [Notifications and messages in the suite](#notifications-and-messages-in-the-suite)). |
| `SUITE_INTERNAL_URL` | (`SUITE_URL`) | The dashboard's address for calls from the server, for example `http://portal:8080` inside the suite's container network. |

Behind a reverse proxy with HTTPS, set `Security__SecureCookies=true` and `Security__TrustedProxies` to the proxy's
address (or `Security__TrustedNetworks` to its network, when its address changes).

## Single sign-on and JSP-IT Business Suite

The application can sign people in through an OpenID Connect provider such as Keycloak, Microsoft Entra ID or any
other standard provider. In [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) this is set up for
you: one sign-in for all the suite's apps, and the suite dashboard shows the application's numbers and each person's
bookings of the day.

Register the application at the provider as a confidential client with:

- redirect URI `PUBLIC_URL/auth/oidc/callback`, post-logout redirect URI `PUBLIC_URL/`;
- PKCE (`S256`) and the scopes `openid profile email`;
- the person's roles for the client in the claim `resource_access.<client id>.roles` (Keycloak's client roles):
  `employee` or `admin`. With several roles the most privileged one counts.

Then set `OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` and `PUBLIC_URL` (see
[Configuration](#configuration)). The sign-in page gets a single sign-on button. A provider on plain `http` (a
local test suite, for example) works only when `OIDC_ISSUER` itself starts with `http://`.

- **People and roles.** At each sign-in the application finds the person's user by the provider's subject, or links
  an existing user with the same email address if the provider has verified it, or creates a new user (in the
  language chosen in the suite, or else that of the browser). The name, email address and role come from the provider at every sign-in, and a role
  set by an administrator in the application is replaced at the next sign-in. A person without either role gets no
  access. A user deactivated in the application stays out.
- **Single sign-on only.** With `AUTH_LOCAL_LOGIN=false` there is no password sign-in and no first-run setup page:
  people, passwords and roles are managed at the provider. The first person with the `admin` role administers the
  application. The sign-in page goes straight to the provider, so a person who is already signed in there gets in
  without a click. The page stays, with its button, after signing out, when it shows a message, and when it already
  went to the provider within the last minute.
- **Signing out** also ends the session at the provider, which returns to the application: its sign-in page says
  that you have signed out.
- **Signing out elsewhere** ends the application's session too: OpenID Connect Back-Channel Logout. Set the client's
  back-channel logout URL at the provider to `/auth/oidc/backchannel-logout` at an address of the application that the
  provider reaches, for example `http://booking:8080/auth/oidc/backchannel-logout`, and have the session id (`sid`) sent
  with it. When the person signs out, or an administrator ends their session at the provider, the application refuses the
  cookies of that session at once, and a page that is open ends within a minute. Other browsers and password sessions go
  on. The application remembers an ended session for at least 30 days and at least as long as its cookies live. If it does not answer
  when the provider calls, its session lasts until it expires. Without single sign-on the address answers 404.
- **Suite summary.** `GET /api/suite/summary` answers the suite dashboard with the person's own bookings today and
  in the next 7 days (linked to *My bookings*) and the number of resources free right now (linked to *Find a
  space*). It accepts only the provider's access tokens whose audience includes the application's client.
- **Suite feed.** `GET /api/suite/feed?date=YYYY-MM-DD&tz=Europe/Helsinki` answers the suite dashboard's "Today"
  feed with the person's own bookings of the day that have not ended (with their start, end and resource, linked
  to the booking) and, as activity, the person's bookings that someone else, such as an administrator, cancelled
  during the day. Employees and administrators alike get only their own bookings, as on *My bookings*. Without
  `date` and `tz` the day is today in the organisation's time zone (*Settings*). The tokens, roles and errors are
  as for the summary, and a bad `date` or `tz` gives 400.
- **Suite agenda.** `GET /api/suite/agenda?from=YYYY-MM-DD&to=YYYY-MM-DD&tz=Europe/Helsinki` answers with the same
  agenda items as the feed, with the same ids, for every day from `from` to `to`: the person's own active bookings
  (recurring bookings are stored one occurrence at a time), at most 500, sorted by their start. `from` and `to`
  are required and the range can have at most 92 days; `tz` defaults to the organisation's time zone. Anything
  else gives 400. With `scope=all`, as the dashboard's "Today" asks, the agenda leaves out the bookings that have
  ended: it has the same bookings as the upcoming list of *My bookings* and the numbers of the summary, for
  employees and administrators alike. An unknown `scope` is ignored. Every item of the feed and the agenda has
  `mine`, which is always `true`. The tokens, roles and errors are as for the feed.
- **Suite notifications.** `GET /api/suite/notifications?since=2026-11-12T08:00:00Z` answers the dashboard's bell and
  notification panel with the person's bookings that someone else, such as an administrator, cancelled (kind
  `booking_cancelled_by_other`), newest first, at most 100. See
  [Notifications and messages in the suite](#notifications-and-messages-in-the-suite).
- **Suite demo data.** `GET /api/suite/demo` tells whether demo data is there (any role); `POST
  /api/suite/demo?tz=Europe/Helsinki` adds one fresh set and `DELETE /api/suite/demo` removes it (the `admin` role
  only, others get 403). Each answers `{"contract": 1, "app": "office-booking", "demo": {"present": true, "items":
  64}}`. The demo data is the office of "Esimerkki Oy" ("Example Ltd" in English, as chosen by `Accept-Language`):
  meeting rooms, desks and shared resources, six fictitious colleagues (such as Maija Virtanen,
  `maija.virtanen@demo.invalid`) and their bookings around today, and bookings of the administrator who added it:
  today, in the coming weeks, in the past, a weekly meeting and one cancelled earlier today. Every row it adds is
  marked as demo data in the database, and existing records are not changed; equipment that already exists under
  the same name is used as it is. The demo users cannot sign in: they have no password, are inactive and are never
  linked by single sign-on. The demo data never sends email: no confirmations of demo bookings, and nothing to the
  demo users' `.invalid` addresses. Removing it deletes only the marked rows. A demo resource or user that a real
  booking needs (for example a real booking of a demo room) stays as an ordinary record; other references to demo
  data, such as who cancelled a booking or equipment added to a real resource, are cleared.

See the suite's [integration contract](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/integration.md).

### Notifications and messages in the suite

With single sign-on and `SUITE_URL`, the top bar has a bell with the number of unread notifications, and the suite
administrators' messages (for example about a service break) appear as banners under the top bar.

- **The bell** shows the person's number of unread notifications from every app of the suite and leads to the
  dashboard's notification panel. Screen readers hear its name and the number in words ("3 unread"), and a new
  notification is announced politely while the page is open. **Banners** say their severity in words ("Notice",
  "Warning"), may have a "Read more" link, and *Dismiss* hides the message here, on the dashboard and in the other
  apps. Both follow the light and dark theme.
- **How it loads.** After the page has appeared, the application's server asks the dashboard (`GET
  /api/suite-bar`) with the person's own access token, waits at most 3 seconds and keeps the answer for a minute; the
  page asks again every 5 minutes while it is visible. The address is `SUITE_INTERNAL_URL`, or `SUITE_URL` without it.
  The application's own `GET /suite-bar` (the checked answer, or 204 when there is no bar) and `POST
  /suite-bar/messages/{id}/dismiss` (with the antiforgery token) serve the same with the session cookie.
- **One language.** The application is in the language the person has chosen in the suite. The dashboard's link
  (`/auth/oidc/login?next=...&lang=fi`) decides the first page, and a page opened in another way follows the `language`
  of the bar: it is saved for the person and the page is loaded again once, unless the person has already typed
  something (then the next page is in the new language). FI/EN in the top bar changes the language here at once and
  tells the dashboard (`PUT /api/suite-bar/language`, at most 3 seconds), so that the other apps follow; if that fails,
  the session keeps its own language. An administrator who changes another person's language changes it only here.
- **Tokens stay on the server.** With single sign-on and `SUITE_URL`, a session keeps the person's access and
  refresh tokens in the server's memory; the session cookie names them only with a random id. A token that expires
  within 30 seconds is refreshed first, once per session at a time. Signing out, or a session that ends because the
  account changed, discards them; a restart of the application forgets them.
- **Nothing breaks.** When the dashboard is down, slow or answers something unexpected, when the session has no
  tokens (signed in with a password, or before a restart) or their refresh fails, there is no bell and no banner, only
  the link back to the dashboard as before. Without `SUITE_URL` or single sign-on the application works alone.
- **Notifications from Office Booking.** `GET /api/suite/notifications?since=...` (an RFC 3339 time; 30 days back
  without it, 400 for anything else) tells the dashboard of the person's own bookings that someone else cancelled:
  an administrator on the booking's page, or by closing a resource or the office for a period (kind
  `booking_cancelled_by_other`, severity `warning`, id `booking:<id>:cancelled`, at the time of the cancellation,
  linked to the booking). What the person did themselves is never a notification, and employees and administrators
  alike hear only of their own bookings. The tokens, roles, errors and languages are as for the summary.

### Booking from other suite apps

Other apps of the suite can see which resources are free and book one for the signed-in person, with that person's
own access token: Meeting Minutes books a meeting room for a meeting, Employee Onboarding a desk or room for a
newcomer's first days. Nothing is set up in Office Booking; the calling app needs its address (`SUITE_BOOKING_URL`).

- **Availability.** `GET /api/suite/bookings/availability?start=...&end=...` (RFC 3339 times with an offset, on one
  day in the organisation's time zone) or `?date=YYYY-MM-DD` (that day's opening hours), with an optional `type`
  (`room`, `desk` or `shared`) and number of `attendees`, lists the resources in use, at most 200, each with
  whether it can be booked then and, if not, a `reason` (`booked`, `unavailable`, `closed`, `outside_opening_hours`,
  `in_past`, `too_far_ahead`, `too_long`, `over_capacity`, `not_on_grid`, `nonexistent_time`) and a translated
  `message`.
- **Booking.** `POST /api/suite/bookings` with `{"resource": "3", "start": "...", "end": "...", "title": "...",
  "attendees": 6, "source": {"app": "meeting-minutes", "title": "...", "url": "https://..."}}` (or `date` instead of
  `start` and `end`) books for the person behind the token, with exactly the rules of the app's own pages: the
  15-minute steps, opening hours, unavailable periods, capacity, longest booking, booking horizon and no overlaps.
  Nobody books for someone else through it. An `Idempotency-Key` header makes a repeated request return the booking
  made earlier (200 and `Idempotent-Replayed: true`); the same key with another body gives 422. The answer has the
  booking's id, `version` (also the `ETag`), status, times, resource and address.
- **Changing and cancelling.** `GET`, `PUT` (the same body; a missing `source` keeps the stored one) and `DELETE`
  `/api/suite/bookings/{id}` read, change and cancel the person's own booking (an administrator's token also others',
  as on the booking's page); `If-Match: "<version>"` refuses a stale change with 412. Cancelling a cancelled booking
  answers the same again.
- **Errors** are `{"error": "...", "message": "..."}`: 400 `validation`, 404 `not_found`, 409 `not_bookable` with
  the `reason` (also `ended` and `cancelled` for a booking that can no longer be changed), 412 `version_mismatch`
  and 422 `idempotency_key_reused`; tokens and roles as for the summary.
- A booking made this way is like any other booking of the person (in *My bookings*, the calendars, emails, the
  feed and the agenda), and its page shows where it came from, with a link ("From: Meeting Minutes: Weekly
  meeting").

### Moving to another suite installation

The suite can move all of an organisation's data from one installation to another, for example from a hosted suite
to your own server, with one export and one import from its dashboard (see the
[suite's README](https://github.com/JSP-IT/jsp-business-suite#readme)). The suite gathers every app's export into one
package and feeds it to the apps of the new, empty installation.

- **Export.** `GET /api/suite/export` (the `admin` role only, others get 403) answers with the whole export document:
  format `office-booking-suite-export`, version 1. Its `data` holds `settings` (organisation name, time zone,
  organizer names, booking horizon, retention), `openingHours` (one entry per weekday), `equipment`, `resources`
  (with the ids of their equipment), `series` (recurrence rules), `bookings` (with their calendar `uid` and
  `sequence`, status, cancellation and series, and for a booking made from another suite app its `source` and
  `suiteKey`) and `unavailablePeriods`, all with their original ids. `users` lists the users (email, name, active,
  and `prefs` with the language and email confirmations) that bookings refer to by `ref` as organizer, canceller
  or sender of an Idempotency-Key. `counts` gives the number of records of each kind. Demo data, passwords, security
  stamps, calendar feed tokens and single sign-on subjects are never exported, and the demo data is left out as its
  removal would leave it: a demo room with a real booking stays, a reference to a demo user, series or equipment is
  cleared. Times are UTC (`2027-03-22T06:00:00Z`), enum values camelCase strings (`meetingRoom`). The same data always
  gives the same document, apart from `exportedAt`.
- **Import.** `GET /api/suite/import` tells whether the application is empty (no resources, equipment, bookings,
  series or unavailable periods of its own; settings, users and demo data do not count), what blocks an import,
  whether there is demo data and which formats it reads. `POST /api/suite/import` with `{"contract": 1, "exportId":
  "...", "document": {...}}` (up to 64 MiB) checks the whole document first, as the application's own forms and the
  database would (lengths, ranges, time zone, references, unique names and calendar ids, no overlapping bookings),
  and then imports it in one transaction: it removes the demo data, replaces the settings and opening hours, and adds
  the records with their ids (PostgreSQL's id sequences are moved past them). A person is matched to the user with
  the same email address (in any case), or created without a password, with the `employee` role, as active as before
  and with their language and email setting, to be linked at their first single sign-on. An application with data of
  its own answers 409 `not_empty`, a document of another format or a newer version 400 `unsupported_format`, and a
  document that is not valid 400 `invalid_document` with a detail; nothing is changed then. The import sends no
  email. `urlRewrites` change the addresses of the bookings' sources in other apps (the longest matching `from`
  first).

## Privacy

The application stores only what booking needs: users' names, email addresses, roles, language and password hashes,
and the bookings (resource, time, title, optional notes and number of attendees, organizer, and for a booking made
from another suite app that app, the title and address of the item there and the request's Idempotency-Key).

- **Private bookings** show only "Booked" to other employees. With *Show organizer names to everyone* turned off,
  employees do not see who booked a resource. Administrators always see the details.
- **Retention:** bookings that ended or were cancelled longer ago than the retention period (default 365 days) are
  deleted automatically once a day, together with ended unavailable periods.
- **Access and portability:** each user can download their data and bookings as JSON in *My account*;
  administrators can do the same for any user (for example for a data subject request).
  In JSP-IT Business Suite, the suite can export all the data to move it to another installation (see
  [Moving to another suite installation](#moving-to-another-suite-installation)).
- **Deletion:** deleting a user deletes their bookings. Deactivating keeps them.
- **Logs** contain booking ids and counts, never titles, notes, names or email addresses.
- **No external services:** no analytics, fonts or scripts from other servers. Email is sent only through the SMTP
  server you configure, and only to the organizer of the booking.

## Security

- Every page except sign-in, first-run setup, the health check and the calendar feed requires signing in.
  Administration pages and exports require the administrator role (HTTP 403 otherwise).
- Passwords are hashed with ASP.NET Core Identity's PBKDF2 hasher and must be at least 10 characters. After five
  failed sign-ins the account is locked for 15 minutes; sign-in and setup are rate limited per IP address.
- Sessions use an encrypted `HttpOnly`, `SameSite=Strict` cookie (`SameSite=Lax` with single sign-on, because the
  session starts on the provider's cross-site redirect back to the application). Changing the password, the role or
  deactivating an account ends its other sessions within a minute, also in open browser tabs. Signing out at the single
  sign-on provider ends the sessions that came from there in the same way.
- Single sign-on uses the authorization code flow with PKCE, `state` and `nonce`; ID tokens are checked for their
  signature, issuer, audience, expiry and nonce before anyone is linked or created. The summary endpoint accepts
  only signed access tokens for the application's client.
- Forms are protected against cross-site request forgery. A strict Content Security Policy (no inline scripts or
  styles), `X-Frame-Options: DENY` and other security headers are sent with every response.
- See [SECURITY.md](SECURITY.md) for reporting vulnerabilities.

## Backup and restore

**SQLite (Docker):** stop the application and copy the volume, or take a consistent copy while it runs:

```bash
docker compose stop app
docker run --rm -v office-booking_data:/data -v "$PWD":/backup alpine tar czf /backup/office-booking-data.tar.gz -C /data .
docker compose start app
```

Restore by extracting the archive into an empty volume. Keep the `keys` folder with the database; without it, users
only need to sign in again.

**PostgreSQL:** use `pg_dump` / `pg_restore` as usual.

## Architecture

- **ASP.NET Core 10 and Blazor** (interactive server rendering) in one process; sign-in pages are plain server-rendered
  forms. No JavaScript framework; the only scripts are Blazor's own.
- **Entity Framework Core 10** with SQLite or PostgreSQL. Each database has its own migrations
  (`src/OfficeBooking/Migrations`), applied at startup.
- `Scheduling/BookingService.cs` enforces every booking rule; `OfficeClock.cs` converts between local time and UTC;
  `Recurrence.cs` expands recurring bookings; `CalendarService.cs` reads calendars and availability.
- `Calendar/ICalendar.cs` writes RFC 5545 calendar files; `Email/EmailNotifier.cs` sends confirmations in the
  background with [MailKit](https://github.com/jstedfast/MailKit).
- `Suite/` has single sign-on (OpenID Connect) and the JSP-IT Business Suite summary, feed, agenda, notifications,
  demo data (`Data/DemoData.cs` adds and removes the demo data), export and import (`Data/SuiteExportData.cs`), the
  booking endpoints (`Suite/SuiteBookings.cs`) and the suite bar (`Suite/SuiteBar.cs` with the token store
  `Suite/SuiteTokens.cs`, shown by `Components/Layout/SuiteBar.razor`).
- Texts are in `Localization/fi.json` and `en.json`; a test checks that both languages have the same keys.

## Development

```bash
dotnet build                                   # warnings are errors; analyzers and code style are enforced
dotnet format --verify-no-changes
dotnet test --solution OfficeBooking.slnx      # SQLite
OB_TEST_PROVIDER=postgres OB_TEST_POSTGRES="Host=localhost;Username=postgres;Password=…" \
  dotnet test --solution OfficeBooking.slnx    # PostgreSQL (each test creates and drops its own database)
dotnet run scripts/check-licenses.cs           # licences of all NuGet packages
```

After changing the data model, add a migration for both databases:

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/OfficeBooking --context SqliteBookingDbContext --output-dir Migrations/Sqlite
dotnet ef migrations add <Name> --project src/OfficeBooking --context PostgresBookingDbContext --output-dir Migrations/Postgres
```

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE) © 2026 JSP-IT. The licences of the dependencies are listed in
[docs/dependency-licenses.md](docs/dependency-licenses.md).
