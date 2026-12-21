# Investigations

[Engineering review](README.md) · [Confirmed findings](findings.md) · [Coverage](coverage.md)

These questions need a reproduction, measurement or decision. For each one,
record the revision, fixture and observed outcome. A passing test can rule out
a particular failure without proving every recovery path. Follow the
[review workflow](README.md#how-a-question-becomes-a-finding) to record a result.

## Accounts and privacy

| Question | Smallest useful check | Decision |
| --- | --- | --- |
| Do diagnostics respect the documented privacy boundary? (H3) | Use synthetic markers in a disposable test run. Check the applicable application, proxy and telemetry outputs against the [identity](../registration.md) and [game](../games.md#realtime-synchronization) contracts. Include a controlled error. | Record which outputs were verified, absent or unavailable. No disclosure has been demonstrated. Keep any sensitive evidence private. |
| Can a signed-in player recover on the same route after offline token expiry? (F06) | Hold the same login, go offline through expiry, then reconnect on My games, a board and a lobby. Compare [AuthSession](../../src/cr-platform-web-app/src/app/identity/auth-session.ts), [board sync](../../src/cr-platform-web-app/src/app/games/game-board-sync.ts) and [lobby state](../../src/cr-platform-web-app/src/app/games/lobby-page.ts). | Check for a usable recovery action on each screen. Distinguish unavailable, checking, signed out and an ambiguous refresh. Preserve [session rotation safeguards](../refresh-tokens.md). |
| Can an abandoned form change the next page? (F07) | Delay [registration](../../src/cr-platform-web-app/src/app/identity/register-page.ts), [sign-in](../../src/cr-platform-web-app/src/app/identity/login-page.ts) or [session recovery](../../src/cr-platform-web-app/src/app/identity/session-recovery-page.ts). Navigate away before success or a confirmation-required response. | Check the URL, confirmation state and return target. Keep valid session updates while preventing navigation by a destroyed view. |
| What happens when guest access changes mid-session? | Extend [guest seat tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameLobbyTests.cs) and [realtime tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameRealtimeTests.cs) with a lost cookie response and revocation during a subscription. | Compare subsequent reads, commands, reconnect and the original subscription with the [guest contract](../games.md#guest-sessions). Record the required behavior for any unspecified case. |

## Background service hosting

The [direct and Aspire measurements for #141](background-service-hosting.md)
support keeping workers in the API for now. Starting the replacement first
cleared the mail backlog faster at the cost of more database sessions.
After a crash, the surviving replica kept working while interrupted
deliveries waited for lease expiry. A [separate Aspire probe](background-service-hosting.md#aspire-replica-recovery)
checked whether the failed replica would restart automatically.

Revisit the hosting choice when delivery targets, provider limits or
representative HTTP load are available. Keep [Quick Play contention](#queue-contention)
separate from retention scheduling.

## PostgreSQL replicas

Which failures must acknowledged writes survive, and which reads can tolerate
lag? Use the [operation audit and failover checks](scaling.md#postgresql-replicas)
when evaluating a standby. Recheck matchmaking, clock settlement and access
decisions against the implementation under review.

## Retry policy by operation

Which operations can safely repeat after the response is lost? Trace the
existing behavior for [mail](../proposals/identity-email-delivery.md#recovery-and-link-validity),
[game commands and invitations](../games.md) and [session rotation](../refresh-tokens.md).
For each, compare failure before execution, after commit and after a lost
reply. Record the actor that can retry, stable request key if any, observable
outcome, expiry and when the caller must read state or stop. Use this matrix
to decide which policies can be shared. Bounded recovery of an abandoned
delivery already has its own scope.

## Seat release

**Product decision and reproduction** (H1). The [participation check](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGameParticipation.cs)
uses persisted status. A [board or list read](../../src/ChessRealms.Platform.Application/Games/GameService.cs)
can settle a due clock. The [release rule](../product-specification.md#participation-across-workflows)
is open.

With a controlled clock, attempt a new start just before, at and one millisecond
after the deadline. Repeat from the same fixture with and without an intervening
read. Compare both seats, Quick Play, direct acceptance, lobby join and rematch.
Record the returned state and confirm that two games can never start for the
same player. Decide when a seat becomes free before classifying a difference.

## Queue contention

**Measurement** (H2). [Join and renewal](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresQuickPlayStore.cs)
can settle all due offers under the shared start lock. The
[cleanup worker](../../src/ChessRealms.Platform.Infrastructure/Games/QuickPlayCleanup.cs)
also drains a bounded batch. The backlog on a running system is unknown.

Compare 0, 10, 100 and 1,000 due offers at fixed concurrency. Separate lock wait,
rows examined, settlement time and p95/p99 start times for search and direct
acceptance. Record worker activity, errors and duplicate outcomes. Change the
locking scheme only if the measured cost warrants it and cross-workflow
exclusion still holds. Use a separate [move benchmark](move-latency.md) for play.

## Browser lifecycle

**Resource use** (F09). [GameLiveUpdates](../../src/cr-platform-web-app/src/app/games/game-live-updates.ts)
creates connections on subscription. A root-provided service alone does not
guarantee a single connection. Count subscriptions, open sockets, HTTP reads
and renewals in one and two tabs before and after 20 route changes and repeated
focus events. Compare list open, board open and both closed. Check that the
counts return to baseline on logout.

**Search continuity.** Start on My games, leave before a reservation, and
check the ticket just before and after 45 seconds from the last renewal.
Repeat with a reservation just before expiry, and with the initiating tab
closed while a second tab stays on My games. Compare against the
[current contract](../games.md#quick-play). Test the
[proposed account behavior](../proposals/account-matchmaking.md) separately
when it exists.

## Lists and mobile use

| Scenario | Evidence to collect |
| --- | --- |
| A new invitation arrives while Active or Finished is selected | Observe whether the recipient notices it without changing filters. Use this to decide whether an invitation indicator is useful. |
| A player returns to a long list | Find a particular older game using the existing filters and Load more. Change rows while paging. Record friction, duplicate or missing rows, and whether the other account's data disappears on account switch. |
| First page after a long absence | [List loading](../../src/ChessRealms.Platform.Application/Games/GameService.cs) resolves overdue active games sequentially. Compare zero and many overdue rows with the same page size. Measure settlement separately from paging before adding a worker. |
| A player makes a move on a narrow screen | Check orientation, clocks, turn, last move, legal destinations, promotion, focus and touch targets. Include the [keyboard case](findings.md#legal-move-hints). |
| The game ends on mobile | Without hints, find Rematch and Review game on the board, then Download PGN in replay. Check the controls with keyboard and assistive technology. |

## Simplification candidates

Try one change at a time on identical fixtures. Compare behavior, elapsed
time and allocations. Keep the current implementation if the change slows
the path, makes behavior harder to verify or has no meaningful benefit.

| Candidate | Compare before changing it |
| --- | --- |
| Player names on board deltas (S1) | [ReadBoardAsync](../../src/ChessRealms.Platform.Application/Games/GameService.cs) resolves names on changed boards even with a cursor. Count [directory reads](../../src/ChessRealms.Platform.Infrastructure/Games/IdentityGamePlayerDirectory.cs) on valid deltas, invalid cursors, snapshots and guest seats. Preserve names on all fallback snapshots and compare response time. |
| Server time conversion (S2) | Compare [My games](../../src/cr-platform-web-app/src/app/games/my-games-list-state.ts), [Quick Play](../../src/cr-platform-web-app/src/app/games/quick-play-session.ts) and [deadline conversion](../../src/cr-platform-web-app/src/app/games/server-deadline.ts). Test ISO and epoch input, missing headers, rounding, skew and local monotonic time before extracting a shared helper. |
| Board synchronization (S3) | Separate pure cursor and snapshot decisions from [request orchestration](../../src/cr-platform-web-app/src/app/games/game-board-sync.ts) only if the cases become easier to follow. Keep [frame application](../../src/cr-platform-web-app/src/app/games/live-game-board.ts) isolated. Compare requests and allocations for gaps, stale frames, fallback, terminal games and account changes. |
