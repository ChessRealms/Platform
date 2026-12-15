# Move latency and clock fairness

[Engineering review](README.md) · [Current protocol](../games.md#realtime-synchronization) · [Storage options](../proposals/live-game-state.md)

**Measurement plan.** Platform supports realtime play and reconnect recovery.
No end-to-end latency distribution or service target was established in this
review. The player-facing question is how much of the opponent's clock elapses
before the opponent can legally reply.

## What is on the path today

1. Player A completes a move, including the promotion choice when needed.
   [Board sync](../../src/cr-platform-web-app/src/app/games/game-board-sync.ts)
   submits an HTTP command with the expected revision.
2. The [store](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGameStore.cs)
   locks the game row. The server checks time and legality, applies the move
   and commits the new revision. The shared matchmaking lock is a separate concern.
3. The [controller](../../src/ChessRealms.Platform.Api/Controllers/GamesController.cs)
   awaits board and list notifications. A refreshes the board after the
   command. B receives `GameChanged` and reads the board, including legal moves.
   The two reads can overlap. Recovery can take a different path.

A small [incremental response](../proposals/incremental-live-game-updates.md)
says little about engine reconstruction, SAN generation or database work.
Measure those costs independently.

## Network model

Let `a` and `b` be each player's round-trip time to the server. Assume symmetric
links, warm connections, one successful move and no processing or rendering
time. These are estimates of the network component only.

| Interval | Current reads | If A received usable state in the response and B in the event |
| --- | --- | --- |
| A input to A confirmed position | 2a | a |
| A input to B ready to reply | 0.5a + 1.5b | 0.5a + 0.5b |
| Start of B's clock to B ready to reply | 1.5b | 0.5b |

At 40 ms on each link the current model gives 80 ms to B's usable board,
including 60 ms after B's clock starts. A fast POST alone cannot establish
either value.

## First experiment

- Pin the commit, Release API, production web build, browser, hardware, region,
  database location and network profile. Use synthetic games. Align clocks on
  the test host, verify skew before and after, and use monotonic local intervals.
- Mark final input, request start, connection and row waits, clock decision,
  engine work, commit, each notification, reread, decode, visible frame and
  enabled legal input. Pair observations by test game, seat, attempt, revision
  and ply. Keep identifiers out of metric labels.
- Start with one 5+0 game. Vary the two RTTs independently (20/20, 40/40,
  20/120, 120/20 and 120/120 ms). Compare 10, 80 and 160 plies, with and
  without extra list tabs. Then hold the network constant and try 1, 10 and
  50 simultaneous games. Record actual moves per second.
- Separate ordinary moves, game endings, rejected commands, missed events and
  reconnects. Count failures and boards that never become actionable. Report
  sample size, p50, p95, p99 and clock time lost. Aim for 10,000 observations
  across repeated runs of the main profile before interpreting p99.

**Candidate budget for discussion.** With visible tabs, 40/40 ms RTT, one
region, 50 games and 10 moves per second, try p95 ≤ 150 ms and p99 ≤ 300 ms
from A's final input to B's usable board. These are proposed thresholds.

## What to try next

| If the delay tracks… | Compare one change at a time |
| --- | --- |
| Network distance | Return usable state on A's successful command, then separately test a recipient-specific update for B. Preserve revision checks and snapshot recovery. |
| Game length | Profile [rules and notation](../../src/ChessRealms.Platform.Infrastructure/Games/EngineGameRules.cs) and [name lookups](investigations.md#simplification-candidates). Compare identical recorded positions and PGN. |
| Rare slow moves | Separate pool and lock waits, commit, notification fan-out, garbage collection, session recovery and browser work. |
| Lost events | Drop one notification on a live socket, then disconnect separately. Measure convergence and verify that a move is applied once. |

Use the same fixtures, correctness checks and failure guarantees for every
variant. Record the result in the [review](README.md) before changing storage.
