# Security policy

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Report them privately through GitHub's
[private vulnerability reporting](https://github.com/JSP-IT/office-booking/security/advisories/new) for this
repository. Include the affected version, a description and, if possible, steps to reproduce. Do not include real
employee information.

We aim to acknowledge reports within 5 business days and will agree on a fix and disclosure timeline with you.

## Supported versions

| Version | Supported |
| --- | --- |
| 0.7.x | Yes |
| < 0.7 | No |

## Scope

Of particular interest: authentication or authorization bypass (including an employee changing, cancelling or
reading the details of someone else's booking, booking on someone else's behalf, or reaching administration),
double bookings that get past the database constraint, session fixation or theft, cross-site request forgery,
cross-site scripting (including through booking titles, notes, resource names or calendar files), SQL injection,
guessing or leaking calendar feed addresses, personal data that remains after a user is deleted or after the
retention period, information disclosure (for example private booking titles or organizer names in calendars,
exports, emails, error messages or logs), and denial of service through a single request.

## How the application protects employee data

- **Authentication:** every page except sign-in, first-run setup, the health check and the calendar feed requires a
  signed-in user. Passwords are hashed with PBKDF2 (ASP.NET Core Identity's password hasher) and must be at least 10
  characters. After five failed sign-ins the account is locked for 15 minutes, and sign-in and setup posts are rate
  limited per IP address. Unknown email addresses take as long to check as known ones. With single sign-on
  (`OIDC_ISSUER`), sign-in uses the OpenID Connect authorization code flow with PKCE, `state` and `nonce`, and ID
  tokens are checked for their signature, issuer, audience, expiry and nonce before anyone is linked or created;
  the suite summary endpoint accepts only signed access tokens whose audience includes the application's client.
  With single sign-on only (`AUTH_LOCAL_LOGIN=false`) there is no password sign-in and no setup page.
- **Suite bar tokens:** with single sign-on and `SUITE_URL`, a session's access and refresh tokens are kept in the
  server's memory only, never in the cookie, the browser or the logs; the cookie holds a random id for them. They are
  sent only to the suite dashboard's configured address, without following redirects, refreshed before they expire
  and discarded at sign-out or when the session ends. The dashboard's answer is checked and its texts are always
  shown escaped; only `http` and `https` links are shown.
- **Suite export and import:** only the `admin` role (from a signed access token) can export all the data or import
  it. The export holds the organisation's bookings and the users' email addresses, names, active state, language and
  email setting, never passwords, security stamps, calendar feed tokens or single sign-on subjects. An import goes
  only into an application without data of its own; the whole document is validated before anything is written, in
  one transaction, and users it creates have no password and the `employee` role.
- **Sessions:** an encrypted, `HttpOnly`, `SameSite=Strict` cookie (`Secure` when `Security__SecureCookies=true`).
  With single sign-on the cookie is `SameSite=Lax`, because the session starts on the provider's cross-site
  redirect back to the application; Lax still keeps it out of cross-site form posts.
  Every request and every open interactive page re-checks the account's security stamp, so changing the password or
  role, or deactivating the account, ends the other sessions.
  Signing out at the single sign-on provider ends the sessions that came from there (OpenID Connect Back-Channel Logout).
  `POST /auth/oidc/backchannel-logout` needs no cookie, because the provider's signed logout token is the authorization:
  its signature, issuer, audience, times and event are checked, and an ID token or an access token is refused. The body
  is limited to 64 KB, and a token with an unknown key cannot make the application fetch the provider's keys repeatedly.
- **Authorization:** checked on the server for every action. Employees can change and cancel only their own
  bookings and see the details of only their own bookings. Administration pages and exports require the
  administrator role.
- **Double bookings:** prevented by the database (a PostgreSQL exclusion constraint or SQLite triggers) in addition
  to the application's checks.
- **Browser protections:** antiforgery tokens on forms, a strict Content Security Policy without inline scripts or
  styles, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin` and
  `Cache-Control: no-store` for signed-in pages and calendar feeds.
- **Calendar feeds:** a 256-bit random token per user, which the user can replace or turn off.
- **Data minimization:** private bookings and organizer names are hidden from other employees as configured; old
  bookings are deleted after the retention period; logs contain ids and counts only.
- **Container:** a chiseled image without a shell or package manager, running as a non-root user.

## Operating it securely

- Serve the application over HTTPS through a reverse proxy, and set `Security__SecureCookies=true` and
  `Security__TrustedProxies` (or `Security__TrustedNetworks`).
- Keep the data volume (database and `keys`) private and backed up.
- Never enable `Seed__SampleData` in production: the sample users have a published password.
- Keep the image up to date; Dependabot proposes updates to the .NET packages and the base images.
