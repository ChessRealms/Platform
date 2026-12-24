# ChessRealms Platform

An open-source platform for playing chess against other people.

## Scope and status

Invite an opponent, share a private link with a guest, or find a 5+0 game
through Quick Play. See [how to play](docs/games.md#play-from-the-web-app)
and the [product roadmap](docs/product-specification.md#roadmap).
A [computer opponent](docs/architecture.md#future-platform-integration) is a possible follow-up.

Browse the [documentation by task](docs/README.md), compare API and web support
in the [feature map](docs/feature-map/README.md), or see
[confirmed findings and open investigations](docs/engineering-review/README.md).

The repository contains a .NET 11 backend, an Angular frontend, and Aspire
orchestration with PostgreSQL and an EF Core migration worker.

## Technology

- C# and .NET 11 for the backend, EF Core 11 with PostgreSQL 19 for persistence.
- Aspire for local orchestration and observability.
- xUnit v3 for tests.
- Angular for the frontend.

## Repository layout

- `src/` — backend and frontend application source code.
- `src/cr-platform-web-app/` — Angular frontend.
- `tests/` — automated tests.
- `docs/` — project documentation.
- `orchestration/` — application orchestration configuration.
- `scripts/` — repository development and maintenance scripts.
- `.github/` — GitHub configuration and CI workflows.

Empty directories may not appear in a fresh clone until files are added.

## Development setup

Install the .NET 11 SDK specified in [`global.json`](global.json). Newer patches
in the same SDK feature band are supported. The SDK includes the runtimes
needed to run the platform and its tests locally.

Choose a Node.js version supported by both [Angular](https://angular.dev/reference/versions)
and the [frontend engines](src/cr-platform-web-app/package.json). Node.js 26.13.1 ships with
npm 11.20.0, matching CI. The frontend's `package-lock.json` is checked in for
reproducible installs.

Shared configuration includes:

- `.editorconfig` for formatting and C# style conventions.
- `.gitattributes` for Git line ending normalization.
- `Directory.Build.props` for shared build settings and NuGet lock file generation.
- `Directory.Packages.props` for central NuGet package version management.
- `NuGet.Config` for package sources.
- `.config/dotnet-tools.json` for repository-local .NET tools.

For version changes, see [how to evaluate and verify dependency updates](docs/dependency-updates.md).

### Aspire CLI bundle

AppHost uses `DnxPinned` to run the Aspire CLI version paired with
`Aspire.Hosting.AppHost` through `dnx`. A global CLI installation is optional.
The first build can download the CLI and prepare its dashboard and orchestration
bundle even with `--no-restore`.

An older cached orchestrator (DCP) can stall .NET resources at startup. To
keep bundles separate, use a writable `ASPIRE_HOME` directory for each
`Aspire.Hosting.AppHost` version. In PowerShell on Windows, run this from the
repository root before building.

```powershell
$packages = [xml](Get-Content -Raw -LiteralPath Directory.Packages.props)
$aspireVersion = $packages.SelectSingleNode("//PackageVersion[@Include='Aspire.Hosting.AppHost']").Version
$env:ASPIRE_HOME = Join-Path $env:LOCALAPPDATA "ChessRealms\Aspire\$aspireVersion"
```

Keep the same value when building and running AppHost or the browser tests.
Run the snippet again in a new shell or after changing Aspire versions.
If startup has already stalled, rebuild the affected project with the new
setting before retrying.

### Backend structure

All projects use the `ChessRealms.Platform` prefix:

- `src/ChessRealms.Platform.Domain` — domain model; no project dependencies.
- `src/ChessRealms.Platform.Application` — application layer; references Domain.
- `src/ChessRealms.Platform.Infrastructure` — persistence and external integrations; references Application.
- `src/ChessRealms.Platform.Api` — HTTP entry point; references Application, Infrastructure, and ServiceDefaults.
- `src/ChessRealms.Platform.MigrationWorker` — console host that applies migrations and exits; references Infrastructure and ServiceDefaults.
- `orchestration/ChessRealms.Platform.AppHost` — PostgreSQL, migration worker, API, and Angular frontend orchestration.
- `orchestration/ChessRealms.Platform.ServiceDefaults` — shared telemetry, health checks, service discovery, and HTTP resilience.
- `tests/` — xUnit v3 projects for API, Application, Domain, Infrastructure, and browser E2E tests.

`PlatformDbContext` stores private standard-chess games and their move history in
PostgreSQL. See [the games API](docs/games.md) for creation, acceptance, moves, and
revision conflicts.

The isolated `Infrastructure/Identity` module provides ASP.NET Core Identity stores
in a separate `IdentityDbContext`, using the `identity` schema in the same PostgreSQL
database. See [architecture decisions](docs/architecture.md) for boundaries and scope.

Registration, confirmation sessions, status/resend, SMTP delivery, and confirmation links
are described in [registration and email confirmation](docs/registration.md). Without
SMTP configuration, email delivery reports `ProviderNotConfigured`.

Email/password login issues RS256 JWT access tokens for confirmed users. See
[login and JWT authentication](docs/login.md) for the `/api/identity` routes and required
signing-key setup. [Rotating refresh tokens](docs/refresh-tokens.md) use persistent
login sessions with an absolute 30-day lifetime and strict reuse detection.

### Build and test

Run from the repository root:

```shell
dotnet tool restore
dotnet restore ChessRealms.Platform.slnx --locked-mode
dotnet build ChessRealms.Platform.slnx --no-restore
dotnet test ChessRealms.Platform.slnx --no-build --no-restore
```

- `Application.Tests` and `Domain.Tests` cover game lifecycle rules such as
  deadlines, rejected moves, timeouts, and rematches. These tests run without Docker.
- `Api.Tests` covers HTTP contracts and authentication. Its games integration
  tests and the Testcontainers tests in `Infrastructure.Tests` require Docker
  with Linux containers. They start temporary PostgreSQL containers, and the
  SMTP pipeline test also starts Mailpit. These tests run independently of AppHost.
- The separate [Identity and Games browser tests](docs/identity-e2e.md) use
  Chromium, Aspire AppHost, PostgreSQL, and Mailpit to cover account and session
  flows, invitations, and live games. Follow the browser setup, then run
  `pwsh -File scripts/test-identity-e2e.ps1` from the repository root.

For the frontend:

```shell
cd src/cr-platform-web-app
npm ci
npm run build
npm test -- --watch=false
```

Use the npm version pinned in the frontend's `package.json`. npm rejects dependency
install scripts without an `allowScripts` decision. The current entries skip scripts
for packages that ship prebuilt binaries. Review new install scripts before updating
the policy, and pin any approvals to the reviewed package version.

AppHost runs the Angular app from its own directory and supplies the API endpoint
to the Angular development server. To run Angular separately at
`http://localhost:4200`, start the API and set `PLATFORM_API_TARGET` to its origin
(for example, `https://localhost:7011`) before `npm start`. The development proxy
forwards `/api/**` and the WebSocket traffic at `/api/games/live`. See the
[frontend setup](src/cr-platform-web-app/README.md#api-connection).

### Continuous integration

The [CI workflow](.github/workflows/ci.yml) runs on pull requests, pushes to
`main`, and manual dispatch. It has three jobs on Ubuntu:

- **Backend** uses the SDK from `global.json`, restores locked dependencies with
  NuGet auditing enforced, builds the solution, and runs the .NET tests. Its
  integration tests use Docker for temporary PostgreSQL and Mailpit containers.
- **Frontend** installs with `npm ci`, builds the development configuration,
  and runs Vitest once.
- **Identity and Games browser tests** starts AppHost and runs the Chromium suite.

Both jobs that install frontend dependencies use the same Node.js release and check
that its bundled npm matches `packageManager` before running `npm ci`.

### Run locally

Provision the API's JWT signing key using the development setup in
[login configuration](docs/login.md#configuration). Missing or invalid JWT configuration
prevents the API from starting; migrations do not require the key.

Start Docker Desktop with Linux containers, then run:

```shell
dotnet dev-certs https --trust
dotnet run --project orchestration/ChessRealms.Platform.AppHost
```

Open the dashboard URL printed in the terminal. AppHost starts PostgreSQL 19
with a persistent Docker volume, waits for database readiness, runs `migrations`,
then starts `api` only if the worker exits successfully. Aspire supplies the
connection strings. The API exposes `/openapi/v1.json`, `/health` (including
database connectivity), and `/alive` in Development.

AppHost also installs the frontend's npm dependencies and starts `web` after
`api` is healthy. Open the HTTPS endpoint for `web` in the dashboard. In
Development, AppHost enables registration auto-confirmation by default. See the
[frontend registration flow](src/cr-platform-web-app/README.md#registration-and-sign-in).

To test real confirmation emails locally, enable the optional Mailpit resource before
starting AppHost with `$env:Mailpit__Enabled = 'true'`. Its local Web UI appears in the
dashboard. AppHost then disables registration auto-confirmation and configures SMTP
and a working HTTPS confirmation link. See [local Mailpit](docs/registration.md#local-mailpit).

The worker has a two-minute timeout, configurable through `Migration__Timeout` (for example, `00:05:00`). Failure or cancellation returns a nonzero exit code and prevents the API from starting. Restart AppHost to run migrations again after changing the model.

### Switch a local checkout to PostgreSQL 19

Start AppHost normally. The first run creates a clean cluster and applies both
sets of EF migrations. Subsequent runs in the same checkout reuse the volume.
Aspire includes the application name and a hash of the AppHost path in the
volume name. The suffix is `-postgres-19-data`. The [official image](https://hub.docker.com/_/postgres)
mounts `/var/lib/postgresql` and stores the cluster under `19/docker`.

The previous `-postgres-data` volume stays separate. EF migrations create the
schema without copying local accounts or games. If you need those records,
keep the old volume and follow the [PostgreSQL upgrade instructions](https://www.postgresql.org/docs/19/upgrading.html)
using a compatible PostgreSQL 18 server to read the old cluster.

To retire an obsolete volume, first verify the new database survives an
AppHost restart. Stop AppHost and check the Docker context. In PowerShell,
match the prefix of the old volume to this checkout's `-postgres-19-data`
volume, including the path hash.

```powershell
docker context show
docker volume ls --filter name=-postgres --format '{{.Name}}'
$oldVolume = Read-Host 'Full name of the old volume ending in -postgres-data'
if ($oldVolume -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_.-]*-postgres-data$') { throw 'Check the old volume name' }
docker volume inspect $oldVolume
docker ps -a --filter "volume=$oldVolume"
```

Only after confirming the old data can be discarded and no container uses
the volume, run `docker volume rm $oldVolume` in the same session.
AppHost never removes the previous cluster.

### Start with a clean PostgreSQL database

For an isolated manual test in Development, pass `--Postgres:Ephemeral=true`
to AppHost. PostgreSQL starts in a temporary `tmpfs` mount and the migration
worker initializes the schema before the API starts. Data from this run is
discarded when the PostgreSQL container stops.

```shell
dotnet run --project orchestration/ChessRealms.Platform.AppHost -- --Postgres:Ephemeral=true
```

In PowerShell, `$env:Postgres__Ephemeral = 'true'` is the equivalent environment
setting. Use `--Mailpit:Enabled=true` as a separate AppHost argument if you want
to test email delivery. For a run with previously saved data, omit the ephemeral
argument and unset `Postgres__Ephemeral` if you set it. The ephemeral run leaves
the default Docker volume available for your next persistent run.

### Add a migration

```shell
dotnet ef migrations add MigrationName --context PlatformDbContext --project src/ChessRealms.Platform.Infrastructure --output-dir Persistence/Migrations
```

For Identity migrations, use `--context IdentityDbContext --output-dir Identity/Persistence/Migrations` instead.

The design-time factories allow scaffolding without starting PostgreSQL or AppHost. For EF commands that connect to a database, set `ConnectionStrings__platform` to the connection string shown in the Aspire dashboard. Apply migrations through MigrationWorker, which migrates both contexts; the API does not migrate the database on startup.

Documentation is maintained in English.

## Working with coding agents

[AGENTS.md](AGENTS.md) contains concise project conventions and verification commands.
Codex uses your app settings; no project-specific permission profile or command rules are required.

## Contributing

Contribution guidelines are maintained at the organization level. Consult those guidelines before submitting a contribution.

## License

Licensed under the [Apache License, Version 2.0](LICENSE).
