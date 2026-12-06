# Dependency licences

Office Booking is released under the [MIT licence](../LICENSE). This page records the licence review of its
dependencies for v0.2.0. `scripts/check-licenses.cs` checks every package in the lock files (direct and
transitive, including test and build-time packages) against the allowed list in CI, so a new dependency with
another licence fails the build.

## Allowed licences

MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, PostgreSQL, ISC and MS-PL. All are permissive and compatible with
distributing the application under MIT.

## Runtime dependencies (in the Docker image and the release packages)

| Package | Version | Licence |
| --- | --- | --- |
| .NET runtime and ASP.NET Core | 10.0 | MIT |
| Microsoft.EntityFrameworkCore.Sqlite | 10.0.15 | MIT |
| Npgsql.EntityFrameworkCore.PostgreSQL (and Npgsql) | 10.0.4 | PostgreSQL |
| MailKit (and MimeKit) | 5.0.0 | MIT |
| Microsoft.AspNetCore.Authentication.OpenIdConnect, Microsoft.AspNetCore.Authentication.JwtBearer | 10.0.15 | MIT |
| Microsoft.IdentityModel (Protocols, Protocols.OpenIdConnect, JsonWebTokens, Tokens, Logging, Abstractions), System.IdentityModel.Tokens.Jwt | 8.19.2 | MIT |

Their dependencies are under MIT, except SQLitePCLRaw (Apache-2.0), which bundles the SQLite library itself (public
domain). The release packages are self-contained and include the .NET runtime (MIT); the Docker image is based on
Microsoft's `aspnet` chiseled image (Ubuntu packages under their own licences, as distributed by Microsoft).

The user interface uses no third-party fonts, icons, scripts or stylesheets. The icon (`wwwroot/favicon.svg`) and
the styles are part of this project.

## Build and test dependencies (not distributed)

| Package | Licence |
| --- | --- |
| Microsoft.EntityFrameworkCore.Design, dotnet-ef | MIT |
| xunit.v3 | Apache-2.0 |
| Microsoft.AspNetCore.Mvc.Testing, Microsoft.Testing.Platform | MIT |
| playwright-core (screenshots only, not in the repository) | Apache-2.0 |

## Checking

```bash
dotnet restore
dotnet run scripts/check-licenses.cs
```
