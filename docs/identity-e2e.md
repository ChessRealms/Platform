# Browser E2E tests for Identity and Games

The suite runs headless Chromium against the Aspire AppHost over HTTPS.
`IdentityBrowserTests` covers accounts and sessions. Its registration test
registers a synthetic account through Angular, opens its Mailpit
confirmation link, signs in, and verifies that a reload gets HTTP 200 from the
refresh endpoint and keeps the user signed in.
The confirmation countdown tests run with the browser clock 45 minutes ahead
and behind. They verify that the resend countdown uses server time and the
original tab detects confirmation after the Mailpit link is opened in another tab.

The session lifecycle tests also verify:

- Closing Chromium and relaunching it with the same profile restores the session
  on `/home` through a real refresh.
- Two tabs sharing cookies queue concurrent refreshes through Web Locks. A
  third page on the same origin holds the lock until both reloads are queued.
  The test observes both refresh requests before verifying that both tabs
  stay signed in.
- Closing a tab with a pending refresh makes the next tab ask for sign-in
  without retrying the refresh. Signing in clears the pending journal and
  a subsequent reload restores the new session.
- If a successful refresh reply never reaches the page, both the original
  tab and a new tab require sign-in without a second refresh request.
- Sign-out ends the active session and updates another tab of the same browser
  context. A separate browser context signed in as the same user can still
  refresh successfully.
- Sign-out everywhere causes the other context's next refresh to return HTTP
  401 and redirects it to sign-in. Already issued access tokens can still be
  valid until they expire.
- Revoking an individual login session from the home page removes that row.
  The revoked context's next refresh returns HTTP 401, and the current
  context still refreshes successfully.
- Password recovery from the sign-in page through Mailpit removes the token from
  the address bar, accepts the new password, and rejects the previous session's
  next refresh.

`GameBrowserTests` verifies that one player can invite another by username
through My games and that both players see White's first move after acceptance.
The invitation appears in an open list without a manual refresh. On acceptance,
it leaves Invitations and appears in an already open Active list. The timed case
drops the incoming list notification and verifies recovery after reconnect.
The 5+0 case checks that both clocks start full, the running clock follows the
turn, and reloading preserves the time saved for the waiting player.
It also verifies that both players see declined and cancelled invitations on an
open board and can reopen them from **Closed invitations** in My games.
The private-link scenario copies a link, opens it while signed out in a separate
browser context, returns to the invitation after sign-in, and plays the first move.
The Mailpit scenarios open confirmation in another tab and return to the same
private invitation after sign-in for a new or unconfirmed account. In the expired
case, the fixture moves the lobby deadline in its temporary database so the
test verifies the real expired response without waiting five minutes.
The guest scenario joins a 5+0 game without signing in, verifies that the guest
can subscribe to live updates, and plays both sides across a guest reload.
The original guest can reopen the link and return to the same board. A third
browser sees a generic unavailable message and cannot open the guest's board.
After the guest clears cookies, the link also shows the unavailable message
and no **Play as guest** button.

The Quick Play scenario cancels an initial search, resumes a new search over
a reload, and recovers the first player's recorded acceptance after another
reload. Both browsers reach the same 5+0 board after the second acceptance
and see White's first move.

Two single-tab cases leave **My games** for a direct invitation or **Home**
before the opponent starts searching. They check that the offer appears on
the current page with the same deadline as the opponent's offer and that
both players reach the same board after accepting.

The cooldown scenario declines three offers, checks that a second tab shows
the restriction, and verifies that reloading preserves its deadline. Advancing
the second tab's browser clock re-enables search without sending a join request.
The server clock stays unchanged. The opponent cancels the restored search
so the shared queue is clear for the next test.

Another scenario accepts from an outdated invitation tab after pairing.
The tab recovers the ready check with its original deadline, and both tabs
for the recipient follow the accepted match. A separate scenario confirms
that accepting a direct invitation ends the sender's search and puts the
invitation game in the sender's Active list.
In the direct-link scenario, Black opens the invitation while signed out,
signs in, returns to the same game, and accepts.
The test reopens the game from Invitations, Active, and Finished in My games.
White plays with the keyboard and Black plays on a touch-enabled mobile viewport.
Each browser sees the other player's move. The test observes a real SignalR
notification, drops a move notification, and verifies that the browser
resubscribes and recovers the missed move after disconnect. Reloading restores
the saved board and move list. The two players can then agree to a draw and
both browsers show the persisted result.
The rematch scenario starts with a resignation, reloads the pending offer, and
accepts in a separate session. Both browsers open the new game with reversed
colors and see its first move. The original result still links to the rematch.
The lobby and untimed rematch scenarios run with opposite browser clock offsets
and verify that both players see a countdown based on the server's deadline.

The game tests also verify that an open board and My games switch to the new
player when another tab signs in as the opponent. Signing out removes both
private views. Signing in from the board reopens the original invitation.

## Run locally

Start Docker with Linux containers. Install the .NET 11 SDK from `global.json`.
Use the [frontend Node.js and npm setup](../README.md#development-setup)
and PowerShell 7. CI uses Node.js 26.13.1 with bundled npm 11.20.0.
On Windows, [set `ASPIRE_HOME` for the current Aspire version](../README.md#aspire-cli-bundle)
before building. Run the following commands from the repository root in the
same PowerShell session.

```powershell
npm ci --prefix src/cr-platform-web-app
$project = 'tests/ChessRealms.Platform.Identity.E2E.Tests/ChessRealms.Platform.Identity.E2E.Tests.csproj'
dotnet restore $project --locked-mode
dotnet build $project --no-restore
pwsh tests/ChessRealms.Platform.Identity.E2E.Tests/bin/Debug/net11.0/playwright.ps1 install --no-shell chromium
dotnet dev-certs https --trust
pwsh -File scripts/test-identity-e2e.ps1
```

The suite uses Playwright's full Chromium build in headless mode for browser
profile persistence. On Linux, use `install --with-deps --no-shell chromium`
to install Chromium's system dependencies. For development certificate trust, follow
the [.NET instructions](https://learn.microsoft.com/aspnet/core/security/enforcing-ssl#linux-specific-considerations).
The CI job exports only the public certificate and adds it to its OpenSSL
certificate search path for Aspire's HTTPS health checks.

Chromium uses an isolated loopback context that accepts the local certificate,
and the test requires HTTPS.

## Isolation and cleanup

Both classes belong to `BrowserTestCollection`, which shares one AppHost per
run with dynamically allocated endpoints, an
ephemeral PostgreSQL container, Mailpit, and an in-memory JWT signing key. Each
test uses a unique account and fresh browser contexts. The restart test uses a
temporary profile directory and deletes it after closing Chromium. PostgreSQL
uses Docker's published loopback port for the test's database health checks and
connections. The AppHost uses the frontend dependencies installed by `npm ci` and
runs the regular migrations before the API. No developer database or external
mail provider is required.

`LocalPostgresTests` checks the PostgreSQL 19 volume name and mount target
in the AppHost model without starting the persistent database. Two temporary
runs check the server major, data directory and absence of a marker from the
previous run. A zero migration timeout forces the worker to exit with code 1.
The test verifies that Aspire blocks API startup in that case.

Aspire owns the normal shutdown of its application resources. The runner also
checks Docker by the unique run label and removes any leftover containers for
that run. PostgreSQL uses tmpfs in this mode to avoid retaining a test volume.
If a local run is forcibly interrupted, use the ID printed at startup:

```powershell
$env:CHESSREALMS_IDENTITY_E2E_RUN_ID = '<printed-run-id>'
pwsh -File scripts/test-identity-e2e.ps1 -CleanupOnly
```

The separate CI job runs the same script and checks cleanup again after failure or
cancellation when the runner is available. Browser traces and mailbox dumps are not
uploaded because they can include confirmation links and session credentials.
