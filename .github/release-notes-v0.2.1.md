Office Booking 0.2.1 makes signing in to the booking system from [JSP Business Suite](https://github.com/JSP-IT/jsp-business-suite) one click shorter.

## Changes

- **Straight to single sign-on**: with single sign-on on and password sign-in off (`AUTH_LOCAL_LOGIN=false`), the sign-in page goes straight to single sign-on, so a person already signed in to JSP Business Suite gets in without a click, also from a bookmark.
- **Signed-out notice**: after signing out the sign-in page stays, with the notice "You have signed out." and the single sign-on button. The page also stays when it shows a message or already went to single sign-on within the last minute.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.2.1`.

## Upgrading

No settings or database changes. With password sign-in on, or without single sign-on, the sign-in page works exactly as before.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.2.1-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
