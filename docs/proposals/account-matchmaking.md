# Account-wide Quick Play

**Status — Discussion** · [Current behavior](../feature-map/matchmaking.md) · [Ready check](quick-play-match-confirmation.md) · [Review evidence](../engineering-review/investigations.md#browser-lifecycle)

## Scope

Follow one search from admission through waiting, reservation and response to
a game ID, cancellation or expiry. Today the [app shell](../../src/cr-platform-web-app/src/app/app.html)
keeps the panel across routes. The [panel](../../src/cr-platform-web-app/src/app/games/quick-play.ts)
provides its session. Only My games renews the 45-second waiting ticket.
[Join and renewal](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresQuickPlayStore.cs)
can trigger pairing. The design below would replace that dependency.

## Agreed direction

| Event | Intended behavior |
| --- | --- |
| Join | One search per account. Any authorized client can recover, cancel or answer it. Keep the original priority and a server cutoff ten minutes from admission through retries and returns to waiting. |
| A tab closes | Keep matching while at least one eligible client is connected. The initiating tab has no special rights. |
| Last eligible connection is lost while waiting | From **server detection**, immediately exclude the player from new pairings. Hold the place until the earlier of 15 seconds or the search cutoff. Other players may pass. |
| Reconnect or API restart | Before both limits, automatically restore the same ticket, order and cutoff. An old disconnect cannot remove the replacement connection. After either limit, require an explicit new search and record no miss for waiting alone. |
| Reservation wins the race with disconnect | All eligible clients see the same offer ID and server deadline. Each account records one response. An existing offer keeps its deadline through disconnect. An unanswered expired offer counts as missed, even without display acknowledgement. |
| Both accept | Commit one game and let every client recover its ID. The automatic navigation policy is open. Preserve [cross-workflow exclusion](../product-specification.md#participation-across-workflows) and the [cooldown policy](quick-play-cooldown.md). |

For example, losing the last client at 09:52 leaves eight seconds to resume.
At 10:00 the search ends even if the reconnect allowance has time left.

## Proposed flow

Use SignalR for account search and confirmation updates. The server can
form pairs without a new Join, browser heartbeat or read. A possible split
keeps client connections in the API and pairing in a worker.

```mermaid
sequenceDiagram
    participant A as Account A, tabs 1 and 2
    participant API as API and SignalR
    participant Q as Queue and reservations
    participant W as Matcher
    participant B as Account B
    A->>API: Subscribe both tabs and join from tab 1
    B->>API: Subscribe and join
    API->>Q: Record tickets and eligibility
    Q-->>W: Eligibility changed
    W->>Q: Recheck both accounts and commit one offer
    Q-->>API: Committed change for both accounts
    API-->>A: Notify both tabs
    API-->>B: Notify eligible clients
    A->>API: Read offer and accept from tab 2
    B->>API: Accept the same offer
    API->>Q: Commit responses and one game
    API-->>A: Recover game ID on both tabs
    API-->>B: Recover the same game ID
```

The API tracks eligible subscriptions by authenticated account and connection.
A guest or board-only connection does not qualify. The matcher needs account
eligibility, including subscriptions that predate Join. Only the API needs
connection IDs. Order disconnect, cancel, reservation and competing starts
at the server. Revalidate both players before commit.

Resolve expired offers even when no client polls. Ticket and offer reads
return state without expiring offers, restoring searches or recording misses.
Recheck the deadline on each answer in case expiry processing is delayed.

Wake the matcher on eligibility changes, including restored searches after
declines and expiry. Notify every affected account after commit, including
changes caused by expiry, cleanup and competing starts. Deduplicate recipients.
A rolled-back transaction sends nothing. Reconcile pending work after a restart
or lost notification.

## Independent implementation choices

If candidate discovery uses a delayed copy, revisit
[matchmaking and ownership](../engineering-review/scaling.md#matchmaking-and-ownership)
when choosing the authority for reservations and competing game starts.

| Decision | Options and evidence needed |
| --- | --- |
| Matcher lifetime | Compare a hosted service and a separate worker. Surviving an API restart requires recoverable tickets. Uninterrupted matching during deployment is a separate availability decision. |
| Queue state | Compare an indexed PostgreSQL queue read on changes, a rebuildable process-local pool and a Redis queue. Measure time to offer, lock waits, rebuild cost and stale candidates. Avoid repeatedly scanning the full pool. |
| API and worker communication | Compare a durable change record with PostgreSQL wakeups against a private gRPC stream carrying presence and committed changes. Redis state and gRPC communication can coexist. A stream needs initial reconciliation, ordering, replay and duplicate handling. |
| Ownership | Decide which write establishes the reservation and prevents concurrent invitations, lobby joins or rematches. Define how stale presence expires after a hard crash. Avoid independent authorities for the same seat. |

## Angular and recovery

- Own the state in a service per verified login in each tab. Removing all
  panel views must leave it running. UI reads state and sends commands.
  Token rotation for the same login preserves deadlines. On account change
  or logout, close subscriptions, clear title and state, and reject old callbacks.
- Share one account subscription among consumers. Keep board subscriptions
  separate under the current [hub contract](../games.md#realtime-synchronization).
  A candidate `QuickPlayChanged` event triggers an authoritative HTTP read.
  Subscribe before reconciliation. Refresh on reconnect and deadline, coalesce
  bursts and repeat a read invalidated in flight. Keep fallback reads until
  server support is known. Remove the custom heartbeat only after presence
  and autonomous pairing cover its responsibilities.
- Give offer actions priority over background reads. Bind responses to the
  displayed offer. Never infer order from UUIDs or event arrival. Recover
  ambiguous commands using server state and the original request identity.
  Distinguish unavailable from idle. A retained match alone cannot establish
  that a game is still active.

## Acceptance checks

1. Two unrelated opponents decline. The remaining two eligible players receive
   exactly one offer without a third Join, polling or heartbeat. Repeat with
   one player paused, then resumed.
2. Close tab 1, answer in tab 2 and race a second device. Both accounts see
   one result. An unrelated account receives no event. Race a direct start
   and verify there is at most one game.
3. Check just before, at and after 15 and 600 seconds. Restart the API during
   grace, restart the worker after reservation and lose one notification.
   Recover the original ticket, offer or game without extending any deadline.
4. Remove the UI, change routes, reconnect and switch logins during a read.
   Verify [subscription counts](../engineering-review/investigations.md#browser-lifecycle)
   and isolation between logins. Keep the one-tab invitation regression.
5. Let one player accept and the other miss the deadline without polling.
   Repeat with frequent reads across the deadline. In both runs, verify that
   the accepting player resumes with the original priority and the other
   records exactly one miss. Check that no read writes either player's state.

## Open decisions and separate work

- If reserved at 09:55, may an offer run until 10:15? No new pairing starts
  after the search cutoff.
- Define eligible subscription capabilities, event payloads, fallback cadence,
  crash detection and availability during deployment.
- Which tabs open the board automatically if another client accepts or closes?
  Preserve manual access everywhere and avoid redirects from historical matches.
- **Active game summary (F02).** The current shell has no independent live-game
  indicator. Consider an account-level Active read across Quick Play, invitations,
  lobbies and rematches. Test leaving the board, a turn change, completion and
  reload. Avoid fetching the whole list on every move.
- **Invitations.** An optional indicator may reuse the account connection.
  First check [discoverability](../engineering-review/investigations.md#lists-and-mobile-use).
  Keep invitation actions and their deadlines distinct from match confirmation.
