# Confirmed findings

[Engineering review](README.md) · [Open questions](investigations.md) · [Resolved on main](#resolved-on-main)

Entries use the [review baseline](README.md) unless they cite a later revision.
The identifiers in parentheses connect the original review and the Angular
lifecycle review. Two identifiers on one row describe the same problem.

## SMTP runs inside the delivery transaction

**Confirmed in code** · [Confirmation at b49192f](https://github.com/ChessRealms/Platform/blob/b49192f3e3dc0b6e44e11948338f72fc8916ba6d/src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/ConfirmationEmailDispatcher.cs#L19-L64) · [Reset at b49192f](https://github.com/ChessRealms/Platform/blob/b49192f3e3dc0b6e44e11948338f72fc8916ba6d/src/ChessRealms.Platform.Infrastructure/Identity/PasswordReset/PasswordResetEmailDispatcher.cs#L19-L67)

Each dispatcher selects one queued row with `FOR UPDATE SKIP LOCKED` and
keeps its connection and row lock through the provider call. Other consumers
can claim different rows. A crash after SMTP acceptance but before commit can
leave the original request queued for another send. The frequency of duplicate
sends and the impact on the connection pool are unknown.

**Next check.** [#139](https://github.com/ChessRealms/Platform/issues/139)
tracks this risk independently of [dispatch isolation](#mail-dispatch).
Pause the sender and inspect the transaction lifetime. Then
interrupt processing after acceptance, restart, and use the first link. Check
the [recovery cases](../proposals/identity-email-delivery.md#recovery-and-link-validity)
with two consumers and a controlled clock.

## Legal move hints

**Confirmed in the template** (U1) · [Chessboard buttons](../../src/cr-platform-web-app/src/app/games/chess-board/chess-board.html)

Selecting a piece applies the `legal` CSS class to valid targets. The accessible
name describes the square and occupant. The pressed state identifies the
selection. Neither exposes a legal destination. The actual experience with a
screen reader still needs a manual check.

**Close when** a keyboard user selecting the starting white pawn on e2 can
distinguish e3 and e4 from d3 through accessible information. Check that
Escape, a changed position and switching accounts clear the hints. Preserve
arrow navigation and the single tab stop.

## Automatic draws

**Test coverage gap** (T1) · [EngineGameRules.ReadPosition](../../src/ChessRealms.Platform.Infrastructure/Games/EngineGameRules.cs)

The adapter maps stalemate, dead position and the 75-move rule. A search of
Platform tests found no explicit assertions naming those three outcomes.
Indirect coverage is possible. There is no demonstrated rules defect.

**Close when** each case has a reproducible position and assertions for the
result, reason, stopped clock, stable reread and exported PGN. Exercise the
last move before the 75-move threshold and checkmate on the boundary.
Start with [play](../../tests/ChessRealms.Platform.Api.Tests/Games/GamePlayTests.cs)
and [replay](../../tests/ChessRealms.Platform.Api.Tests/Games/GameReplayTests.cs).

## Resolved on main

| Earlier observation | What changed | Evidence |
| --- | --- | --- |
| Confirmation could exhaust the reset timeout (M1) | [Each dispatch](../registration.md#email-dispatch) gets its own scope and timer. Either queue can finish while the other stalls. | [#144](https://github.com/ChessRealms/Platform/pull/144) · [verification](#mail-dispatch) |
| Email cleanup depended on idle queues | [Scheduled cleanup](../registration.md#email-cleanup) runs during dispatch, skips locked rows and preserves active work. | [#143](https://github.com/ChessRealms/Platform/pull/143) · [verification](#email-cleanup-depends-on-idle-queues) |
| A slow refresh blocked answers and offline buttons stayed active at zero (F08) | A response supersedes the refresh. Expiry blocks new commands while an in-flight answer can finish. | [#133](https://github.com/ChessRealms/Platform/pull/133) · [regression results](#answering-a-match-offer) |
| Leaving My games hid a pending offer (Q3, F01) | The signed-in panel keeps observing the ticket across routes. The original one-tab reproduction missed three offers and triggered a cooldown. | [#131](https://github.com/ChessRealms/Platform/pull/131) · [Home and invitation cases](../../tests/ChessRealms.Platform.Identity.E2E.Tests/GameBrowserTests.cs#L329-L373) |
| Repeated heartbeat after a missing ticket (Q1, F03) | Stop renewing that ID and retry the current-state read even after a transient failure. | [#131](https://github.com/ChessRealms/Platform/pull/131) · [Quick Play tests](../../src/cr-platform-web-app/src/app/games/quick-play.spec.ts) |
| Recovered Join kept its retry key (Q2, F04) | A matching recovered ticket clears the pending attempt. After cancellation the next search gets a new key. | [#131](https://github.com/ChessRealms/Platform/pull/131) · [session](../../src/cr-platform-web-app/src/app/games/quick-play-session.ts) |
| An expired invitation displayed stale search state (F05) | The shared panel owns search status. The closed board no longer displays its own one-time result. | [#131](https://github.com/ChessRealms/Platform/pull/131) · [board test](../../src/cr-platform-web-app/src/app/games/game-page.spec.ts#L381-L390) |
| Shipped work appeared in future plans (D1) | The roadmap now distinguishes delivered features and remaining decisions. | [#132](https://github.com/ChessRealms/Platform/pull/132) · [roadmap](../product-specification.md#roadmap) |
| Live update documentation lagged the implementation (D2) | The contract describes revision notifications, incremental reads and recovery. | [#132](https://github.com/ChessRealms/Platform/pull/132) · [synchronization](../games.md#realtime-synchronization) |
| The browser guide described outdated guest-link and cooldown expectations (D3) | The guide matches used-link access and the countdown across tabs and reload. | [#132](https://github.com/ChessRealms/Platform/pull/132) · [browser guide](../identity-e2e.md) |

### Mail dispatch

The [old worker](https://github.com/ChessRealms/Platform/blob/d3db6b1a4c6d067601ce42b895d84533b69177c5/src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailWorker.cs#L20-L30)
awaited confirmation and then reset under one 30-second timeout. Delaying
the writes after Mailpit acceptance by 27 seconds for confirmation and five
seconds for reset exhausted the first reset transaction's budget. In the
original reproduction the worker tried to record reset success twice for
one request. After the [#137](https://github.com/ChessRealms/Platform/issues/137)
fix the same experiment required one write.

**Verified on [e1f1225](https://github.com/ChessRealms/Platform/commit/e1f12250de60115bd3e0bcd3c893c41237ebae83).**
All five [worker cases](https://github.com/ChessRealms/Platform/blob/e1f12250de60115bd3e0bcd3c893c41237ebae83/tests/ChessRealms.Platform.Infrastructure.Tests/IdentityEmailWorkerTests.cs#L84-L173)
passed with PostgreSQL and Mailpit. With a controlled clock and a 28-second
test timeout, reset committed at five seconds while confirmation was still
pending. Confirmation committed at 27 seconds. Stalling either queue let
the other finish. The stalled dispatch disposed its context and resumed
with a fresh one. A failed write and shutdown both left pending work queued.
This closes M1. [Interruption after SMTP acceptance](#smtp-runs-inside-the-delivery-transaction)
remains a separate risk.

To repeat from the repository root with Docker running, build the
[solution](../../README.md#build-and-test) and run
`dotnet test tests/ChessRealms.Platform.Infrastructure.Tests --no-build --no-restore --filter FullyQualifiedName~IdentityEmailWorkerTests`.

### Email cleanup depends on idle queues

The [old loop](https://github.com/ChessRealms/Platform/blob/b49192f3e3dc0b6e44e11948338f72fc8916ba6d/src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailWorker.cs#L30-L54)
skipped deletion whenever either queue handled a row. The merged tree at
[d3db6b1](https://github.com/ChessRealms/Platform/commit/d3db6b1a4c6d067601ce42b895d84533b69177c5)
matches the [tested change](https://github.com/ChessRealms/Platform/actions/runs/49758033436)
for [#138](https://github.com/ChessRealms/Platform/issues/138).
[PostgreSQL tests](https://github.com/ChessRealms/Platform/blob/d3db6b1a4c6d067601ce42b895d84533b69177c5/tests/ChessRealms.Platform.Infrastructure.Tests/IdentityEmailCleanupTests.cs)
cover two intervals during a blocked send, expiry before deletion,
retention boundaries, concurrent batches and rollback.

### Answering a match offer

Both focus cases and the offline case failed before the fix. After merge,
all 18 Quick Play tests passed on [ddd424d](https://github.com/ChessRealms/Platform/commit/ddd424dbe68a75f238a3ce66c32883acbc448d15).
The [six new cases](https://github.com/ChessRealms/Platform/blob/ddd424dbe68a75f238a3ce66c32883acbc448d15/src/cr-platform-web-app/src/app/games/quick-play.spec.ts#L96-L217)
use controlled HTTP responses and time. The five related Chromium cases
on the fix branch covered navigation and match flow.

To repeat the focused check from `src/cr-platform-web-app`, run
`node node_modules/@angular/cli/bin/ng.js test --watch=false --include src/app/games/quick-play.spec.ts`.
