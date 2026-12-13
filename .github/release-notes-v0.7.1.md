Office Booking 0.7.1 fixes signing out with single sign-on after a change of language. No other changes.

## Fixed

- **Signing out after a change of language** now also ends the session at the single sign-on provider of [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite). Before, the new session cookie of the language change lost the ID token, so the provider was not told which session to end, and the person stayed signed in to the suite and its other apps.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.7.1`.

## Upgrading

No settings or database changes. Replace the image or the package and restart. Sessions whose language was changed before the upgrade still lack the ID token: signing in again gives a session that signs out properly.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.7.1-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
