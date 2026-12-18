# Confirmed findings

[Engineering review](README.md) · [Open questions](investigations.md) · [Resolved on main](#resolved-on-main)

Entries use the [review baseline](README.md) unless they cite a later revision.
The identifiers in parentheses connect the original review and the Angular
lifecycle review. Two identifiers on one row describe the same problem.

## SMTP runs inside the delivery transaction

**Confirmed in code** · [Confirmation at b49192f](https://github.com/ChessRealms/Platform/blob/b49192f3e3dc0b6e44e11948338f72fc8916ba6d/src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/ConfirmationEmailDispatcher.cs#L19-L64) · [Reset at b49192f](https://github.com/ChessRealms/Platform/blob/b49192f3e3dc0b6e44e11948338f72fc8916ba6d/src/ChessRealms.Platform.Infrastructure/Identity/PasswordReset/PasswordResetEmailDispatcher.cs#L19-L67)

At the original review point, both dispatchers held a connection and
row lock through SMTP. A crash after acceptance could leave a queued
request with no record of the submission. Both queues now commit an
attempt before SMTP and check ownership again before saving the result.

**Verification.** At [2b7061d](https://github.com/ChessRealms/Platform/commit/2b7061d9ff0667fb58c8c9860cccf8b12d2320f3)
the [confirmation](../../tests/ChessRealms.Platform.Infrastructure.Tests/ConfirmationEmailLeaseTests.cs)
and [reset](../../tests/ChessRealms.Platform.Infrastructure.Tests/PasswordResetEmailLeaseTests.cs)
tests pause the sender and verify a closed connection and no current
transaction. The [rollout rehearsal for #155](../../tests/ChessRealms.Platform.Infrastructure.Tests/MailpitEmailPipelineTests.Rollout.cs)
used two independent in-process hosts with the API's Identity services,
one consumer per queue per host, shared test Data Protection keys,
PostgreSQL 18.3 and Mailpit 1.34.0. All accounts were synthetic.

| Check | Result in each queue |
| --- | --- |
| Historical mixed-version run | With leases off, [92ca0d7](https://github.com/ChessRealms/Platform/commit/92ca0d7fa4b8b367c43e9052907b6733d83a517c) and 2b7061d delivered each other's requests on the expanded schema. Confirmation readers agreed on queued and sent status. Cooldowns suppressed duplicates. Cleanup removed eight-day-old terminal rows. No attempts were created. |
| Replacement | Enqueuing a second request for the same account cancelled the first with the newer ID and zero attempts. Only the newer reached Mailpit. |
| Pause A before submission or after acceptance | After forced lease expiry B took attempt two. A's late result left B in control. One delivery retained its ID and creation time, with one quota charge. Mailpit received one message if A stopped before submission and two if A stopped after acceptance. |
| First links | B redeemed A's first confirmation and reset links after recovery. Both reset links failed after the password changed. |
| Restart with outstanding work | A recorded interruption left `Queued` with `AvailableAt`. Restarting with zero recoveries closed it as `Failed`. With the default limit, the next claim was attempt two. A restart skipped the live lease. After expiry another restart closed it as `Uncertain`. No third attempt or SMTP submission occurred. |

To repeat the current regression suite with Docker, [build the solution](../../README.md#build-and-test)
and run `dotnet test tests/ChessRealms.Platform.Infrastructure.Tests --no-build --no-restore --filter FullyQualifiedName~MailpitEmailPipelineTests`.
The mixed-version check used a temporary build of the earlier Infrastructure
assembly as the peer, with the same application contracts. That check
predates removal of the switches. The current suite exercises the shared
quotas, cleanup and attempt history with two lease-capable hosts.

**Cross-version rollback.** Three additional runs used a separate build of
2b7061d with both leases enabled. The current code applied
`RequireEmailDeliveryLeases` and committed the starting state in both
queues. The [rollback target](../registration.md#email-worker-startup-and-rollback)
then handled the same rows without reversing the migration.

| Starting state | Result on 2b7061d |
| --- | --- |
| Requeued after attempt one, one recovery allowed | Attempt two reached Mailpit once per queue. The current build redeemed both links using the shared test keys. |
| Same rows, zero recoveries allowed | Both closed as `Failed` after one attempt. Mailpit received nothing. |
| Abandoned second attempt, one recovery allowed | Both live leases were skipped. After forced expiry and restart, both closed as `Uncertain` with two attempts and no SMTP submission. |

The temporary assemblies are outside the regular suite. The checked-in
restart tests rebuild the current hosts after the transaction commits.
These checks verify the ownership and bounded recovery prerequisite from
[#139](https://github.com/ChessRealms/Platform/issues/139) for
[#140](https://github.com/ChessRealms/Platform/issues/140).

## Email delivery concurrency

The [load test](../../tests/ChessRealms.Platform.Infrastructure.Tests/MailpitEmailPipelineTests.Load.cs)
ran one worker host against PostgreSQL 18.3 and Mailpit 1.34.0. Each run
warmed both queues with three sends, then released 40 confirmations and
20 resets together for distinct synthetic accounts. Each submission added
100 ms of simulated provider latency before the real SMTP call.

| Consumers (confirmation + reset) | Max wait for claim (confirmation / reset) | Sends/s | Mean SMTP | Peak DB connections | Expired leases |
| --- | --- | ---: | ---: | ---: | ---: |
| 1 + 1 | 5.20 s / 2.56 s | 11.31 | 7.83 ms | 3 | 0 |
| 2 + 1 | 2.61 s / 2.64 s | 21.06 | 14.03 ms | 4 | 0 |

Both runs completed all 60 sends. Wait runs from the common enqueue time
to the start of each attempt. Throughput spans first claim to final completion
across both queues. SMTP time excludes the injected delay. Peak usage counts
simultaneous EF connection checkouts by dispatch and cleanup on the worker
host, excluding the observer. These are individual local runs. Network
latency, provider throttling and replica count can change the results.

Start with **2 + 1** if the provider allows three simultaneous submissions
per active API process and the aggregate send rate fits its quota. The second
confirmation consumer roughly halved the longest confirmation wait here.
Use **1 + 1** when only two connections per process are available. Check
[replica sizing](../registration.md#email-dispatch) and repeat with representative
traffic before raising either count. Mailpit cannot establish an external
provider's capacity.

The [two-host test](../../tests/ChessRealms.Platform.Infrastructure.Tests/MailpitEmailPipelineTests.Concurrency.cs)
holds sends open on one shared database with limits of 2 + 1 and 1 + 2.
It checks that a free consumer makes progress during a slow send, each
active send has a separate context, and shutdown leaves interrupted work
recoverable. A second test finishes older requests after their replacements.

To repeat the measurements after building with Docker available, run

```shell
dotnet test tests/ChessRealms.Platform.Infrastructure.Tests --no-build --no-restore --filter FullyQualifiedName~MeasureEmailBacklogWithMailpit --logger "console;verbosity=detailed"
```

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
This closes M1. The [lease tests](#smtp-runs-inside-the-delivery-transaction)
cover interruption after SMTP acceptance. The current worker tests pause
the result write under its own timeout and verify recovery after expiry.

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
