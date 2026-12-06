Office Booking 0.2.0 adds single sign-on and makes the booking system part of [JSP Business Suite](https://github.com/JSP-IT/jsp-business-suite): one sign-in for the suite's apps and each person's bookings on the suite dashboard.

## Highlights

- **Single sign-on** with any OpenID Connect provider, such as Keycloak or Microsoft Entra ID: authorization code flow with PKCE, a sign-in button and sign-out at the provider. Set `OIDC_ISSUER`, `OIDC_CLIENT_ID`, `OIDC_CLIENT_SECRET` and `PUBLIC_URL` (or `Email__AppUrl`).
- **People and roles from the provider**: users are linked by the provider's subject or a verified email address, or created at their first sign-in, and get their role (employee or admin) from the provider's client roles at every sign-in.
- **Single sign-on only** with `AUTH_LOCAL_LOGIN=false`: no passwords, no first-run setup page and no adding users in the application.
- **Suite summary endpoint** `GET /api/suite/summary`: the person's own bookings today and in the next 7 days, and the resources free right now, each linked to the matching page.
- **Trusted proxy networks**: `Security__TrustedNetworks` accepts address ranges such as `172.16.0.0/12`, for a reverse proxy in a container network.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.2.0`.

## Upgrading

The database (SQLite or PostgreSQL) is migrated automatically on start. Without the new settings Office Booking works exactly as before.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.2.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
