# Review coverage

[Engineering review](README.md) · [Investigations](investigations.md) · [Feature map](../feature-map/README.md)

**Partial review.** Five paths were traced across layers in the first pass.
The tables distinguish those traces from narrower inspections and list what
still needs evidence. Links point to examples of code and tests. They do not
imply that every case ran at the [reviewed revision](README.md).

## Paths traced across layers

| Player path | Where to follow the implementation | Evidence and remaining work |
| --- | --- | --- |
| Register, confirm, sign in, rotate or recover | [Session](../../src/cr-platform-web-app/src/app/identity/auth-session.ts) → [identity endpoints](../../src/ChessRealms.Platform.Api/Controllers) → [identity persistence and mail](../../src/ChessRealms.Platform.Infrastructure/Identity) | [Browser tests](../../tests/ChessRealms.Platform.Identity.E2E.Tests/IdentityBrowserTests.cs) cover session changes. [Dispatch tests](../../tests/ChessRealms.Platform.Infrastructure.Tests/IdentityEmailWorkerTests.cs) cover slow writes and cancellation. The [two-host rehearsal](findings.md#smtp-runs-inside-the-delivery-transaction) covers interruption and rollback. Check [offline recovery](investigations.md#accounts-and-privacy). |
| Join a queue, answer, leave or recover | [Search session](../../src/cr-platform-web-app/src/app/games/quick-play-session.ts) → [API](../../src/ChessRealms.Platform.Api/Controllers/QuickPlayController.cs) → [store](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresQuickPlayStore.cs) → [offer](../../src/ChessRealms.Platform.Domain/Games/QuickPlayOffer.cs) | [Concurrency tests](../../tests/ChessRealms.Platform.Api.Tests/Games/QuickPlayTests.cs), [browser cases](../../tests/ChessRealms.Platform.Identity.E2E.Tests/GameBrowserTests.cs) and [response regressions](findings.md#answering-a-match-offer). Investigate [tabs](investigations.md#browser-lifecycle) and [backlog](investigations.md#queue-contention). |
| Invite by username or share a guest seat | [Invitation flow](../feature-map/invitations-and-lobbies.md) → [lobby](../../src/cr-platform-web-app/src/app/games/lobby-page.ts) → [guest sessions](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGuestSessions.cs) | Compare host, joining account, guest and unrelated visitor before and after link use. [Lobby tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameLobbyTests.cs) cover seat access. [Session loss and revocation](investigations.md#accounts-and-privacy) remain open. |
| Play, settle clocks, review and export | [Board sync](../../src/cr-platform-web-app/src/app/games/game-board-sync.ts) → [service](../../src/ChessRealms.Platform.Application/Games/GameService.cs) → [game](../../src/ChessRealms.Platform.Domain/Games/Game.cs) → [engine adapter](../../src/ChessRealms.Platform.Infrastructure/Games/EngineGameRules.cs) | [Lifecycle tests](../../tests/ChessRealms.Platform.Application.Tests/Games/GameServiceLifecycleTests.cs) and [replay](../../tests/ChessRealms.Platform.Api.Tests/Games/GameReplayTests.cs). Check [draw endings](findings.md#automatic-draws), [seat release](investigations.md#seat-release) and [latency](move-latency.md). |
| Reconnect or change accounts | [App shell](../../src/cr-platform-web-app/src/app/app.html) → [realtime client](../../src/cr-platform-web-app/src/app/games/game-live-updates.ts) → [hub](../../src/ChessRealms.Platform.Api/Realtime/GameHub.cs) → [authoritative read](../games.md#realtime-synchronization) | [Realtime tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameRealtimeTests.cs). Recheck missed events, resource disposal and stale responses across [login and route changes](investigations.md#browser-lifecycle). |

## What survives navigation

| State | Current owner and lifetime |
| --- | --- |
| Signed-in identity | [AuthSession](../../src/cr-platform-web-app/src/app/identity/auth-session.ts) spans routes. Token rotation keeps the login key. A new login replaces the [account game scope](../../src/cr-platform-web-app/src/app/games/game-session-page.ts). [Guest access](../../src/cr-platform-web-app/src/app/games/guest-game-session-page.ts) has a separate scope. |
| Search and confirmation | The [app shell](../../src/cr-platform-web-app/src/app/app.ts) mounts a [Quick Play panel](../../src/cr-platform-web-app/src/app/games/quick-play.ts) per login outside the router outlet. Its service survives route changes while that panel exists. Each tab has its own client state. A cross-tab message triggers a server read. |
| Lists and invitations | [MyGamesListState](../../src/cr-platform-web-app/src/app/games/my-games-list-state.ts) owns the visible filter and pages. [GamesPage](../../src/cr-platform-web-app/src/app/games/games-page.ts) can recover pending creation requests from tab storage for the same login. |
| Board and replay | [GameBoardSync](../../src/cr-platform-web-app/src/app/games/game-board-sync.ts) follows the open board. Selection, focus, promotion and [replay](../../src/cr-platform-web-app/src/app/games/game-replay-page.ts) are view state. A previous match ticket cannot establish that a game is still active. |

## Behavior to preserve during refactoring

- Check [how each caller handles a lost reply](retry-recovery.md#decision-matrix)
  before changing retries.
- The [creation request check under the creator lock](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGameStore.cs#L164-L175)
  closes the race between the initial lookup and concurrent creation.
- The [second acceptance record](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresQuickPlayStore.cs#L139-L164)
  protects the player from a false miss when game creation rolls back.
  See the [rollback case](../../tests/ChessRealms.Platform.Api.Tests/Games/QuickPlayTests.cs#L521-L566).
- [Revocation](../refresh-tokens.md#session-management) prevents future refresh.
  An already issued access token retains its documented lifetime.
- Keep game outcome, clock stop and revision consistent. Preserve
  [snapshot fallback](../../src/cr-platform-web-app/src/app/games/game-page.spec.ts)
  and [refreshes during pagination](../../src/cr-platform-web-app/src/app/games/my-games-list-state.spec.ts).

## Focused inspections and remaining checks

| Area | Evidence reviewed | Next evidence needed |
| --- | --- | --- |
| My games | [List state](../../src/cr-platform-web-app/src/app/games/my-games-list-state.ts) and [cursor tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameListTests.cs) | [Long lists and discoverability](investigations.md#lists-and-mobile-use) |
| Board, rematch and replay | [Board controls](../../src/cr-platform-web-app/src/app/games/chess-board/chess-board.ts), [clock and rematch tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameClockAndRematchTests.cs) | [Mobile use](investigations.md#lists-and-mobile-use), accessible hints and old game records. Replay a fixed corpus before and after an Engine upgrade and compare results, SAN, clocks and PGN. Engine internals are outside this review. |
| Architecture and maintainability | [Dependency boundaries](../architecture.md#boundaries) and the source paths above | Trace a time-control change, a guest expiry change and board recovery from rule to test. Record ambiguous ownership or duplicate conversions. Evaluate [small refactors](investigations.md#simplification-candidates) against identical behavior and cost. |
| Migrations and runtime | [Two-context migration worker](../../src/ChessRealms.Platform.MigrationWorker/MigrationService.cs) and [AppHost ordering](../../orchestration/ChessRealms.Platform.AppHost/AppHost.cs) | Use a disposable database. Interrupt between contexts, restart and verify migrations, retained data and readiness before traffic. Check health behavior in the intended deployment environment. |
| Diagnostics | [Service defaults](../../orchestration/ChessRealms.Platform.ServiceDefaults/Extensions.cs) and [notification handling](../../src/ChessRealms.Platform.Api/Realtime/GameNotifications.cs) | [Privacy verification](investigations.md#accounts-and-privacy) and actual export coverage |
| Dependencies and CI | [Build and test workflow](../../.github/workflows/ci.yml), [package versions](../../Directory.Packages.props), lockfiles and [image references](../../build/ContainerImages.cs) | Check the actual run for the reviewed SHA, locked restores, advisory results, action pins and image provenance. Reading configuration alone cannot establish these outcomes. |

## Completing a review

1. Fix the scope to a commit. Reconcile every [capability](../feature-map/README.md)
   with the routes, endpoints, hubs, workers, stores and workflows at that commit.
   Track generated files, migrations and external components separately.
2. Expand a row into concrete scenarios. For each, record **rule · actor ·
   normal and rejected cases · failure or retry · evidence · result · SHA**.
   Include both seats, account boundaries, concurrent actions and lost replies
   where applicable. Note discrepancies between docs, code and tests.
3. Mark each check **unreviewed**, **partial**, **blocked** with a reason or
   **verified** with evidence. A reproduced defect can complete a check while
   its [finding](findings.md) stays open. Use the [build instructions](../../README.md#build-and-test)
   and [browser setup](../identity-e2e.md#run-locally) for reproducible runs.
4. Report verified checks divided by all agreed checks at that revision.
   Count blocked and partial checks in the denominator. Publish exclusions and
   missing evidence. The inventory is still open, so there is no overall percentage.
