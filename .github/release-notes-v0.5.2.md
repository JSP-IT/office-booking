Office Booking 0.5.2 adds a dark theme: the booking system now follows the device's light or dark setting, like the [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) dashboard.

## Changes

- **Dark theme**: with the device set to dark, every page turns dark: finding a space, the day, week and month calendars, my bookings, the booking form, administration, and the sign-in and error pages. Free, booked, unavailable and closed times keep their colours, adjusted for a dark background, and text and controls meet the WCAG AA contrast ratios. Form controls, date pickers and scrollbars follow the setting too. Printed pages stay light.
- **Easier to read in light**: the grey secondary text of the light theme is slightly darker, so that it meets the WCAG AA contrast ratio.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.5.2`.

## Upgrading

No settings or database changes. There is no switch: the theme follows the device's setting.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.5.2-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
