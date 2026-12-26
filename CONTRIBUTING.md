# Contributing

Thank you for helping to improve Office Booking. Bug reports, translations, documentation and code are all welcome.

## Reporting issues

- Search the existing issues first.
- For bugs, describe what you did, what you expected and what happened, and include the version, browser, database
  (SQLite or PostgreSQL) and how you run the application. For time problems, include the office time zone, the
  date and time you entered and what you expected; daylight-saving changes are a common source of surprises.
- Never include real employee information in issues or screenshots; use made-up names.
- Report security problems privately as described in [SECURITY.md](SECURITY.md), not in public issues.

## Development setup

Requirements: the [.NET 10 SDK](https://dotnet.microsoft.com/download), exactly the version in `global.json`.
Docker is optional (for PostgreSQL tests and the image).

The SDK is pinned because the packages are restored in locked mode, and the SDK adds an implicit package whose
version follows the SDK. To move to a newer SDK, change the version in `global.json` and in the `Dockerfile`'s
`sdk` image together, then update the lock files with `dotnet restore OfficeBooking.slnx --force-evaluate`.

```bash
dotnet run --project src/OfficeBooking     # http://localhost:5280, Development settings with sample data
```

Sign in as `admin@example.com` or `employee@example.com` with the password `demo-password`. Delete
`src/OfficeBooking/office-booking.db` to start over.

## Before you open a pull request

```bash
dotnet build                                   # warnings are errors
dotnet format --verify-no-changes
dotnet test --solution OfficeBooking.slnx
dotnet run scripts/check-licenses.cs
```

Run the tests on PostgreSQL as well when you change queries or the data model:

```bash
docker run -d --name ob-pg -e POSTGRES_PASSWORD=test -p 55432:5432 postgres:18-alpine
OB_TEST_PROVIDER=postgres OB_TEST_POSTGRES="Host=localhost;Port=55432;Username=postgres;Password=test" \
  dotnet test --solution OfficeBooking.slnx
```

## Guidelines

The lasting rules of the application, for people and AI agents alike, are in
[.github/copilot-instructions.md](.github/copilot-instructions.md); [AGENTS.md](AGENTS.md) points there.

- **Booking rules belong in `BookingService`**, never only in the user interface, and need tests. Overlaps must
  stay protected by the database constraint.
- **Times:** store UTC, convert with `OfficeClock`, and test both sides of a daylight-saving change.
- **Data model changes** need a migration for both SQLite and PostgreSQL (see the README). CI checks that the
  migrations match the model.
- **Texts:** add every new text to both `Localization/en.json` and `Localization/fi.json`. A test checks that the
  keys and placeholders match and that every key used in the code exists.
- **No inline styles or scripts:** the Content Security Policy blocks them. Use classes in `wwwroot/app.css`.
- **Privacy:** do not log names, titles, notes or email addresses; do not add external services, fonts or
  analytics.
- **Dependencies:** only permissively licensed packages (see [docs/dependency-licenses.md](docs/dependency-licenses.md));
  `scripts/check-licenses.cs` runs in CI. Package versions are locked; run `dotnet restore --force-evaluate` after
  changing `Directory.Packages.props`.
- Update [CHANGELOG.md](CHANGELOG.md) under *Unreleased*.

## Releases

Maintainers update `VERSION`, move the *Unreleased* changelog entries under the new version, add
`.github/release-notes-vX.Y.Z.md`, and push a `vX.Y.Z` tag after the changes are merged. The release workflow
tests, builds the packages for each platform and publishes the GitHub release.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE).
