# Dependency updates

## Review workflow

1. [Inspect current versions](#inspect-current-versions) for a general review.
   For a specific update or Dependabot PR, start with the [affected component](#which-checks-to-run).
2. [Evaluate the release](#evaluate-the-release). Decide whether to update,
   coordinate related changes, defer or investigate.
3. [Apply the change](#apply-a-focused-change). Trace the affected projects
   and review the manifest and lockfile diff.
4. [Verify the change](#verify-the-change) using the checks for every applicable row.
5. [Report the results](#pull-request-checklist), including any remaining risks.

See the [Node.js and npm example](#nodejs-and-npm-example) for a complete walkthrough.

## Inspect current versions

Run the relevant block in PowerShell 7 from the repository root.

**Backend and browser tests.** After [locked restores](#locked-restores)
for the current checkout, list requested and resolved versions by project.
The [browser project](../tests/ChessRealms.Platform.Identity.E2E.Tests/ChessRealms.Platform.Identity.E2E.Tests.csproj)
is outside the [solution](../ChessRealms.Platform.slnx).

```powershell
$e2e = 'tests/ChessRealms.Platform.Identity.E2E.Tests/ChessRealms.Platform.Identity.E2E.Tests.csproj'
dotnet package list --project ChessRealms.Platform.slnx --no-restore &&
dotnet package list --project $e2e --no-restore
```

Follow a project's `PackageReference` to [Directory.Packages.props](../Directory.Packages.props)
for the declared version. Check its `packages.lock.json` for the resolved
dependency tree, or add `--include-transitive` to either command.

**Frontend.** Compare the ranges in [package.json](../src/cr-platform-web-app/package.json)
with the direct versions in [package-lock.json](../src/cr-platform-web-app/package-lock.json).
This command reads the lockfile even if `node_modules` is missing or stale.

```powershell
npm --prefix src/cr-platform-web-app ls --package-lock-only --depth=0
```

## Which checks to run

| Change | Version sources | Recommended local checks |
| --- | --- | --- |
| [.NET SDK or runtime](#sdk-and-runtimes) | [global.json](../global.json), project files, [CI](../.github/workflows/ci.yml) | Backend, browser, startup |
| [NuGet package or .NET tool](#nuget-and-tools) used outside tests | [Central versions](../Directory.Packages.props), [tool manifest](../.config/dotnet-tools.json) | Backend, plus browser for affected flows |
| Test-only package | [Central versions](../Directory.Packages.props) or [frontend manifest](../src/cr-platform-web-app/package.json), consuming test projects | Run every suite that uses the package |
| [EF Core or Npgsql](#nuget-and-tools) | [Infrastructure](../src/ChessRealms.Platform.Infrastructure/ChessRealms.Platform.Infrastructure.csproj), central versions | Backend, both EF models, browser, startup |
| [Aspire](#aspire) | [AppHost project](../orchestration/ChessRealms.Platform.AppHost/ChessRealms.Platform.AppHost.csproj), central versions | Backend, browser, startup |
| [Node.js or npm](#nodejs-and-npm-example) | [CI](../.github/workflows/ci.yml), [package.json](../src/cr-platform-web-app/package.json) | Version check, mismatch simulation, frontend, browser |
| [Angular, TypeScript or other frontend package](#frontend-packages) used outside tests | [Manifest](../src/cr-platform-web-app/package.json), [lockfile](../src/cr-platform-web-app/package-lock.json) | Frontend, browser |
| [PostgreSQL or Mailpit](#container-images) | [ContainerImages.cs](../build/ContainerImages.cs) | Backend, browser, startup |
| [GitHub Actions](#github-actions) | [Workflows](../.github/workflows/) | Check each affected job on its normal trigger |

Jump to [locked restores](#locked-restores), [backend](#backend),
[frontend](#frontend), [browser tests](#browser-tests) or [AppHost startup](#startup).
Include browser tests for sign-in, email delivery, game flows or web startup.
For example, verify MailKit with backend and browser tests. For
`Microsoft.Playwright`, run the browser suite.

[Dependabot](../.github/dependabot.yml) checks NuGet at the root and in the
separate browser project, npm in the web app and GitHub Actions weekly.
It groups `@angular/*` version updates and skips Angular majors and TypeScript
minor and major version updates. Plan those upgrades manually. Check SDKs,
runtimes, local tools, the Node/npm pair, image pins and setup docs yourself
even when a bot opens the PR.

## Evaluate the release

Compare the declared pin or range with the resolved lockfile version or
installed tool. Find the candidate in the publisher's release list. Verify
the registry, exact package, owner and upstream repository. Read the intervening
release notes, migration guides and advisories. For a vulnerability, identify
the affected direct or transitive package and the first compatible fix.

| Decision | When to use it |
| --- | --- |
| Update | The fix or feature is useful and the candidate fits the current stack. |
| Update together | A peer range, runtime or bundled tool requires another change. Include only those related edits. |
| Defer | A required component is incompatible. Record what would unblock the update and any security mitigation. |
| Stop and investigate | The publisher, registry, permissions, install scripts or hashes changed unexpectedly. |

Review unfamiliar code before running it. Follow the [repository approval rules](../AGENTS.md#dependencies-tools-and-artifacts)
for new dependencies, tools, registries and scripts. Keep audit, signature,
TLS and permission checks in place. Report blocked checks explicitly.

## Apply a focused change

Start with a clean working tree. Use PowerShell 7 from the repository root
unless stated otherwise. Extend the [verification table](#which-checks-to-run)
only when a new dependency introduces a different version source or check.

### SDK and runtimes

Compare `dotnet --version` and `dotnet --list-runtimes` with the
[setup requirements](../README.md#development-setup). `latestPatch` permits
SDK patches in the same feature band. Keep `TargetFramework` unchanged for
an SDK-only update. For a runtime migration, check every project in the
[solution](../ChessRealms.Platform.slnx), the [browser project](../tests/ChessRealms.Platform.Identity.E2E.Tests/ChessRealms.Platform.Identity.E2E.Tests.csproj),
the SDK selected by CI and the Playwright output path.

### NuGet and tools

Find direct references and existing resolutions before editing the central
version. Substitute the package under review for MailKit.

```powershell
git grep -n 'Include="MailKit"' -- '*.csproj' &&
git grep -n '"MailKit": {' -- '**/packages.lock.json'
```

Use your checkout's search results and follow `ProjectReference` links to
identify affected projects. In this example, MailKit has one direct consumer
and appears in five lockfiles. Restoring the two test projects below also
covers API, MigrationWorker and Infrastructure. Use unlocked restores only
to regenerate affected graphs.

```powershell
dotnet restore tests/ChessRealms.Platform.Api.Tests -p:EnforceNuGetAudit=true &&
dotnet restore tests/ChessRealms.Platform.Infrastructure.Tests -p:EnforceNuGetAudit=true &&
git diff -- '**/packages.lock.json'
```

Keep existing lockfiles. Trace added or removed transitive packages to their
parents. Check `requested`, `resolved`, `contentHash` and [allowed sources](../NuGet.Config).
Investigate any hash change for an unchanged version.

For EF upgrades, check Core, Relational, Design, Identity stores, Npgsql's
supported EF range and Aspire integration together. Match the `dotnet-ef`
major to EF Core. After editing the tool manifest, run
`dotnet tool restore && dotnet ef --version`.

### Aspire

AppHost uses `Microsoft.NET.Sdk` with explicit Aspire hosting packages.
Check their compatibility with the PostgreSQL integration and
`Aspire.Hosting.Testing`. The browser project references AppHost, so check
both lockfiles. `DnxPinned` selects the CLI paired with
`Aspire.Hosting.AppHost`. A stale cached orchestrator (DCP) can stall startup.
Follow the [bundle setup](../README.md#aspire-cli-bundle) before building
to prepare the matching dashboard and DCP.

### Frontend packages

In `src/cr-platform-web-app`, [verify Node and npm](#check-the-installed-pair).
Check [Angular compatibility](https://angular.dev/reference/versions) and
locked peer ranges. Align framework, compiler and compiler-cli, then check
CLI and build tooling. For example, defer TypeScript 6.1 while Angular 22
requires 6.0.x.

After editing package ranges or engines, run `npm install --package-lock-only`
and review `git diff -- package.json package-lock.json`. Trace transitive
changes and check `resolved` hosts, `integrity` and `hasInstallScript`.
Inspect lifecycle scripts before installation. Preserve [strict-allow-scripts](../src/cr-platform-web-app/.npmrc)
and `allowScripts` decisions. After installation, use `npm explain <package>`
to identify a dependency's parent and `npm audit` to review advisories.

### Container images

Verify the publisher's registry repository and release tag. For example,
run `docker buildx imagetools inspect docker.io/library/postgres:19.0`
with the candidate tag. Compare the multi-platform index digest with the
publisher's release, verify available signatures or provenance and check
target platforms. Update the tag and index digest together. AppHost and
integration tests share the pin. Check migrations and email delivery with
disposable data. For a PostgreSQL major upgrade, change the [AppHost volume
suffix](../README.md#switch-a-local-checkout-to-postgresql-19) with the image.
Check the mount target, server major, data directory and persistence after
restart. Keep the volume name stable for patch updates.

### GitHub Actions

Resolve the upstream release to a commit. For example, compare the SHA of
[setup-node v7.2.0](https://github.com/actions/setup-node/releases/tag/v7.2.0)
with both CI references.

```powershell
git ls-remote --exit-code https://github.com/actions/setup-node.git 'refs/tags/v7.2.0' 'refs/tags/v7.2.0^{}' &&
git grep -n 'actions/setup-node@' -- .github/workflows
```

Use the peeled `^{}` commit for annotated tags. Review the code and action
manifest between pins for runtime, runner, input, cache and permission changes.
Update the full commit SHA and version comment at each use, including subpaths.
Preserve token permissions and event boundaries.

## Verify the change

Follow the [build and test instructions](../README.md#build-and-test). Use Docker with
Linux containers for integration and browser tests. On Windows, set
[`ASPIRE_HOME`](../README.md#aspire-cli-bundle) before building and set it to
the same value in each new session. Run each block as a unit. `&&` skips
subsequent commands on failure. Resolve failures before moving to the next block.

### Locked restores

Run this block before backend or browser checks. Repeat it after changing
dependency inputs. [Build settings](../Directory.Build.props) audit transitive
packages and promote NU1903 and NU1904 to errors under enforcement.

```powershell
$e2e = 'tests/ChessRealms.Platform.Identity.E2E.Tests/ChessRealms.Platform.Identity.E2E.Tests.csproj'
dotnet tool restore &&
dotnet restore ChessRealms.Platform.slnx --locked-mode -p:EnforceNuGetAudit=true &&
dotnet restore $e2e --locked-mode -p:EnforceNuGetAudit=true
```

Expect successful restores with no additional lockfile changes. Investigate
feed errors and audit warnings before accepting the result.

### Backend

```powershell
dotnet build ChessRealms.Platform.slnx --no-restore &&
dotnet test ChessRealms.Platform.slnx --no-build --no-restore
```

For EF changes, check both snapshots after building. Investigate unexpected
schema changes before generating a migration.

```powershell
$project = 'src/ChessRealms.Platform.Infrastructure'
dotnet ef migrations has-pending-model-changes --project $project --context PlatformDbContext --no-build &&
dotnet ef migrations has-pending-model-changes --project $project --context IdentityDbContext --no-build
```

### Frontend

In `src/cr-platform-web-app`, [check the installed pair](#check-the-installed-pair)
before running the development build and Vitest.

```powershell
npm ci &&
npm run build -- --configuration development &&
npm test -- --watch=false
```

### Browser tests

If you skipped the frontend suite, run the [version check](#check-the-installed-pair)
and `npm ci` in `src/cr-platform-web-app`. After [locked restores](#locked-restores),
build the browser project from the repository root. The
[runner](../scripts/test-identity-e2e.ps1) skips restore and build.

```powershell
dotnet build tests/ChessRealms.Platform.Identity.E2E.Tests --no-restore
```

Complete the [Chromium and HTTPS steps](identity-e2e.md#run-locally) for your
OS, then run `pwsh -File scripts/test-identity-e2e.ps1`. Check the suite
result and container cleanup.

### Startup

Separately, follow [local startup](../README.md#run-locally) with the
development JWT setup and an [ephemeral database](../README.md#start-with-a-clean-postgresql-database).
Confirm database readiness, completed migrations, API health and a reachable
web app in the dashboard.

## Node.js and npm example

1. Compare `NODE_VERSION` in [CI](../.github/workflows/ci.yml) with
   `engines.node` and Angular's supported range. The manifest can accept a
   newer Node major than Angular supports.
2. Read the candidate's [release notes](https://nodejs.org/en/blog/release/v26.13.1)
   and check its archive entry. For example, [Node.js 26.13.1](https://nodejs.org/en/download/archive/v26.13.1)
   bundles npm 11.20.0. Select the verified distribution without a global npm override.
3. Set the shared `NODE_VERSION` and [package.json](../src/cr-platform-web-app/package.json)
   `packageManager` together (`26.13.1` and `npm@11.20.0` in this example).
   Preserve both `setup-node` references, npm caching and local engine support.
   Update [setup](../README.md#development-setup) and [browser instructions](identity-e2e.md#run-locally)
   if needed. A toolchain-only update can leave the lockfile unchanged.
4. Run both checks below, then [frontend](#frontend) and [browser tests](#browser-tests).
   Confirm the actual versions and successful installation in both CI jobs
   for the reviewed commit.

### Check the installed pair

In `src/cr-platform-web-app`, compare both versions with the release archive.
This check expects CI's current single-quoted `NODE_VERSION` format.

```powershell
$ci = Get-Content -Raw ../../.github/workflows/ci.yml
if ($ci -cnotmatch "(?m)^  NODE_VERSION: '([^']+)'") { throw 'Check the CI pin format' }
$node = "v$($Matches[1])"
$installed = node --version
if ($installed -cne $node) { throw "Expected $node, got $installed" }
$expected = (Get-Content -Raw package.json | ConvertFrom-Json).packageManager
$actual = "npm@$(npm --version)"
if ($actual -cne $expected) { throw "Expected $expected, got $actual" }
Write-Output "$node $actual"
```

### Simulate a mismatch

In **Bash** from `src/cr-platform-web-app`, compare the inner check below
with `&restore-frontend` in CI and confirm the browser job uses
`*restore-frontend`. This local simulation replaces npm with a function.

```bash
check_pair() (
  set -eu
  simulated="$1"
  npm() {
    case "$1" in
      --version) printf '%s\n' "$simulated" ;;
      ci) echo 'Reached npm ci (simulation)' ;;
      *) return 2 ;;
    esac
  }
  expected_npm="$(node -p "require('./package.json').packageManager")"
  actual_npm="npm@$(npm --version)"
  if [[ "$actual_npm" != "$expected_npm" ]]; then
    printf 'Expected %s from setup-node, got %s\n' "$expected_npm" "$actual_npm" >&2
    exit 1
  fi
  npm ci
)
version="$(node -p "require('./package.json').packageManager.slice(4)")"
check_pair "$version"
check_pair "$version-rc.1"
```

Only the matching case should reach the installation marker. The second
case should report a mismatch and exit 1. Neither case installs packages.

## When verification is complete

Verification is complete when all applicable checks pass, locked restores
leave lockfiles unchanged and you can explain every dependency and lockfile
change. Report any failed or blocked checks as incomplete.

## Pull request checklist

- [ ] Record old and new versions, rationale, upstream release and advisories.
- [ ] Explain related pins, transitive changes, scripts and compatibility risks.
- [ ] List commands, directories and results. Distinguish local simulations
  from actual CI runs and [Dependency Review](../.github/workflows/dependency-review.yml).
- [ ] Note skipped or failed checks, blockers and when to revisit deferred work,
  including scheduled checks such as [Scorecard](../.github/workflows/scorecard.yml).
