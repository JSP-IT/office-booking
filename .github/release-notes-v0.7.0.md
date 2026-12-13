Office Booking 0.7.0 brings the bell of [JSP-IT Business Suite](https://github.com/JSP-IT/jsp-business-suite) and the suite administrators' messages into the top bar, and tells the suite dashboard when someone else cancels your booking.

## Highlights

- **Bell**: with single sign-on and `SUITE_URL`, a bell next to the link back to the dashboard shows your number of unread notifications in the whole suite and opens the dashboard's notification panel. Screen readers hear the number in words, and a new notification is announced politely while the page is open.
- **Messages from the administrators**: the suite's messages, for example about a service break, appear as banners under the top bar, with the severity in words, a "Read more" link and *Dismiss*, which hides the message in every app of the suite. Light and dark theme.
- **Notifications** `GET /api/suite/notifications`: when an administrator cancels your booking, on its page or by closing a room or the office for a period, the dashboard's bell tells you (kind `booking_cancelled_by_other`), in Finnish or English. What you did yourself is never a notification.
- **Safe and quiet**: the server calls the dashboard with your own access token, which stays in the server's memory and never reaches the browser; it is refreshed before it expires and discarded when you sign out. The bar waits at most 3 seconds and keeps the answer for a minute. When the dashboard is down, slow or answers something unexpected, there is simply no bell and no banner, and the page works as before.
- **Container images** for `linux/amd64` and `linux/arm64`: `ghcr.io/jsp-it/office-booking:0.7.0`.

## Upgrading

No database migration. A new optional setting `SUITE_INTERNAL_URL` gives the dashboard's address for calls from the server (in the suite's compose `http://portal:8080`); without it `SUITE_URL` is used. Sessions that started before the upgrade have no stored tokens: the bell appears after the next sign-in. Without `SUITE_URL` or single sign-on nothing changes.

See the [changelog](https://github.com/JSP-IT/office-booking/blob/main/CHANGELOG.md) for details.

## Downloads

`office-booking-v0.7.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`.
