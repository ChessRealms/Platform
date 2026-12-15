# Active game state and move durability

**Status — Discussion** · [Current persistence](../games.md#persistence-and-rules) · [Measurement plan](../engineering-review/move-latency.md)

Should an active game stay ready for its next move in memory? Decide where
commands run, when a move is safe to acknowledge and how clients reach the
right state after a failure. These decisions are independent of
[matchmaking](account-matchmaking.md).

## Where the next move runs

| Option | Command path | Compare |
| --- | --- | --- |
| Current PostgreSQL implementation | [Lock the game](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGameStore.cs), reconstruct the engine from the record and commit the change. | Pool and lock wait, engine work, record size and commit latency. |
| One in-process owner per game | Serialize commands by game ID against a ready engine object. Reload after eviction or restart. | Memory per active game, command wait, allocations, checkpoint and recovery costs. |
| Shared state in Redis | Read a version, run the rules in C# and conditionally commit the next revision. Discard a losing computation. | Network round trips, serialization, retries, engine reconstruction and durability. |

Redis could also hold checkpoints for a local owner. A checkpoint must restore
participants, history needed for repetition and draw claims, clocks, deadlines,
result, rules version and revision. FEN alone cannot restore those guarantees.

Order moves, draws, resignation and timeout together. Verify participant type
and ID, turn, revision and deadline at the server decision point. Reject stale
timers. If persistence fails, discard or rebuild speculative state before the
next command. Publish committed changes only.

## When to acknowledge a move

Keep synchronous persistence as the baseline. If measurements justify moving
SQL off the command path, compare a durable journal and an asynchronous SQL
writer under the same failure guarantees.

1. Atomically check the expected revision and append the command outcome.
   Include a stable command identity, participant or system cause, server
   timing, position or status change and the resulting revision. Validate
   ownership on writes if a game can move between processes.
2. Acknowledge and notify after the durable write. If the write result is
   ambiguous, recover by command identity before processing another command.
3. Update SQL and its last applied revision in one transaction. Acknowledge
   consumption after commit. Verify duplicates, recover missing revisions in
   order and rebuild from a checkpoint plus subsequent entries.
4. While SQL lags, prevent a second game start and allow a valid rematch only
   from the confirmed result. Keep a newer board from regressing to an older
   list or replay. Specify what players see while history catches up.

Removing SQL calls from a move and continuing play through a database outage
are different goals. The latter also requires guest access, reconnect, names,
clocks and participation checks to work under that failure.

## When to consider multiple instances

Start with one instance for comparison. Revisit distribution if measurements
show a capacity limit or deployments require ongoing play. Compare shared
PostgreSQL plus cross-instance SignalR delivery, shared state with conditional
writes, and routing each game to one owner. For ownership transfer, a stale
owner must be unable to commit after its replacement takes over.

## Decision tests

- Define which failures an acknowledged move must survive. At minimum, test
  API and writer restarts. Decide storage-node loss, recovery time and acceptable
  history lag separately.
- Stop before append, after append but before reply, and after SQL commit but
  before consumer acknowledgement. Inject a duplicate, a gap and a stalled
  writer. Compare board, clocks, result, replay and PGN after recovery.
- Put opponents on different instances. Race two commands for one revision,
  reconnect to another instance and resume a former owner after handoff.
  Verify one committed result and converging views. During uncertainty, withhold
  acknowledgements and measure both players' clock impact.
- Delay SQL and race a rematch with Quick Play. Check exclusive participation
  and eventual release. Keep the simpler synchronous path if it meets the
  agreed latency and recovery goals.
