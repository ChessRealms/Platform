# Scaling options for future designs

**Discussion only.** Link the relevant section when a design changes who
owns a decision, how quickly a read must reflect a write or which failures
a player can experience. The examples reflect
[8e7786b](https://github.com/ChessRealms/Platform/tree/8e7786b5349cbb21b21785d13580a89ee6169c67).
Recheck them against the actual code when choosing a deployment.

## Choose the question first

| If we need to… | Compare | What would settle it? |
| --- | --- | --- |
| Serve more players or keep HTTP available during releases | One API and multiple API replicas | Request latency, connection recovery and update delivery between players on different replicas. See [live games](../proposals/live-game-state.md#when-to-consider-multiple-instances). |
| Reduce time in a work queue | Fixed consumers, [adaptive consumers](../proposals/adaptive-email-consumers.md) and more processes at equal total concurrency | Oldest ready age, time to completion, provider quota and connection use. Check the [SQL ownership model](background-service-hosting.md#which-work-can-run-concurrently) first. |
| Keep background work running through API releases | [API-hosted, dedicated and scheduled work](background-service-hosting.md#deployment-choices) | Interrupted work per release, independent scaling needs and operational cost. |
| Match players independently of HTTP requests | [Account-wide Quick Play](../proposals/account-matchmaking.md) with an API-hosted or independently deployed matcher | Time to offer, recovery after disconnect and which transaction prevents two starts for the same player. |
| Survive loss of a database server | A single PostgreSQL writer with a standby available for promotion | Which acknowledged outcomes can be lost, time to resume writes and how the former writer is excluded. |
| Reduce load from reads | An optimized query on the writer, a dedicated read model or selected reads on a standby | Read load removed, acceptable staleness, fallback traffic and total cost. |

## PostgreSQL replicas

**Separate investigation.** Both [Platform](../../src/ChessRealms.Platform.Infrastructure/DependencyInjection.cs)
and [Identity](../../src/ChessRealms.Platform.Infrastructure/Identity/DependencyInjection.cs)
use the `platform` connection. The [hosting measurements](background-service-hosting.md#experiment)
used one writable PostgreSQL instance. A second API process says nothing about
replication lag or database failover.

Start with one authoritative writer. A standby for failover can be useful even
if all application reads stay on the writer. A [hot standby](https://www.postgresql.org/docs/18/hot-standby.html)
can serve read-only queries but cannot claim work with `SELECT FOR UPDATE`.
[Asynchronous replication](https://www.postgresql.org/docs/18/warm-standby.html)
can return older data and lose recent commits on promotion. Compare the commit
latency and availability cost of synchronous replication if that loss is
unacceptable. Waiting for replay with `remote_apply` covers the participating
synchronous standbys. Another replica can still be behind.

### Audit by operation

**Current behavior at [8e7786b](https://github.com/ChessRealms/Platform/tree/8e7786b5349cbb21b21785d13580a89ee6169c67).**
A [ticket read](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresQuickPlayStore.cs)
can resolve a due offer. Game reads can settle an elapsed clock, even for
[replay and PGN](../../src/ChessRealms.Platform.Application/Games/GameService.cs#L158-L188)
through `GetFinishedGameAsync` and `GetAsync`. These side effects are temporary.

**Design goal.** API reads return state without changing it. [Quick Play](../proposals/account-matchmaking.md#proposed-flow)
handles offer expiry and the game lifecycle handles clock expiry, even when
nobody polls. Commands still check deadlines before accepting an answer or a
move. After the redesign, trace each read again and check authorization and
freshness before routing it to a replica. Keep each write transaction on one
connection to the writer.

| Path | What to verify before routing a read elsewhere |
| --- | --- |
| [Mail](background-service-hosting.md#which-work-can-run-concurrently) and [sessions](../../src/ChessRealms.Platform.Infrastructure/Identity/Sessions/RefreshTokenService.cs) | Keep claims, eligibility checks, quota decisions, revocation, token rotation and finalization on the writer. A stale account stamp or missing consumed token can change the decision. |
| [Matchmaking](#matchmaking-and-ownership), invitations, lobbies and rematches | Keep reservation, cooldown, participation and game creation coordinated. A delayed read can suggest candidates only if the authority rechecks them at commit. |
| [Boards and My games](../../src/ChessRealms.Platform.Application/Games/GameService.cs) | After a revision notification or reconnect, ensure the board never regresses or reports an older turn as current. |
| Replay and PGN | For immutable finished history, check current access, the final revision and completeness of move timings before serving a copy. |

### Matchmaking and ownership

The [participation lock](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGameParticipation.cs)
coordinates competing starts on one database. A future matcher might select
candidates from a local index, presence stream or read replica. If it sees
a player who just joined a lobby, what rejects that stale candidate? Where
does a disconnect take effect? What lets a reconnect recover the committed
offer or game if the notification was lost?

Revisit these questions when presence, queue ownership or persistence changes.
The invariant to preserve is one committed outcome for competing starts,
regardless of where candidate discovery runs.

### Evidence for a later decision

1. Record the revision, operation, authoritative store, minimum visible
   revision or tolerated delay, permitted fallback and what the player sees
   if freshness cannot be established. Avoid routing every GET to a replica.
2. In a disposable environment, compare writer-only reads with selected
   replica reads. Delay replay after a move, a session revocation, an offer
   acceptance and a game finish. Reconnect through a different API. Check
   authorization and monotonic revisions, including the fallback to the writer.
3. Test [failover](https://www.postgresql.org/docs/18/warm-standby-failover.html)
   separately. Interrupt a commit before its reply, exclude the old writer,
   promote a standby and reconnect pools. Reconcile durable identities before
   retrying. Check for lost acknowledged moves, replayed refreshes, duplicate
   starts and SMTP acceptance without a recorded result.
4. Measure replication delay, recovery time, lost acknowledged operations,
   p95 and p99 latency, pool and lock waits, fallback rate and load per node.
   Compare against explicit workload goals. Keep the simplest topology that
   meets the required guarantees.
