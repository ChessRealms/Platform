# Background service hosting

[Investigation #141](https://github.com/ChessRealms/Platform/issues/141) · [API registration](../../src/ChessRealms.Platform.Api/Program.cs) · [Email contract](../registration.md#email-dispatch)

**Recommendation.** Keep the workers in the API for now. In both local
experiments, one process with six mail consumers cleared the queue about as
fast as two processes with three each. With two replicas, one kept taking
work while the other restarted. Start the replacement first if the SMTP
and PostgreSQL budgets allow the overlap. Consider a separate mail deployment
when API releases interrupt too many deliveries or scaling HTTP would exceed
those budgets. Keep the PostgreSQL queues and their ownership checks.

## Experiment

We ran eight scenarios twice with each of two launch methods, for **32 runs**
against the [API at 8e7786b](https://github.com/ChessRealms/Platform/blob/8e7786b5349cbb21b21785d13580a89ee6169c67/src/ChessRealms.Platform.Api/Program.cs).
Both experiments ran locally outside the regular test suite.

- **Direct** launched the API processes with `dotnet`.
- **Aspire** used `Aspire.Hosting.Testing` 13.6.5 with the Aspire 17.0.1
  bundle. Each API was a named `AddExecutable` resource with
  `WithExplicitStart()`. The harness started each replacement explicitly,
  including after a crash. A [separate probe](#aspire-replica-recovery)
  tested what happened without that instruction.

Each process ran the same .NET 10.0.16 Debug build on Windows with all API
hosted services. Each run used fresh PostgreSQL 18.3 and Mailpit 1.34.0
containers on Docker Desktop, a synthetic signing key and a shared test
Data Protection key ring.

1. **Release the backlog.** The harness seeded 120 confirmations and 60 resets
   for distinct accounts directly in PostgreSQL. It waited for HTTP to respond
   and for each initial replica to run all four cleanup loops. One SQL statement
   made both queues eligible at the same database timestamp.
2. **Control capacity.** Each process ran two confirmation consumers and one
   reset consumer except in the 4 + 2 comparison. A local TCP relay delayed
   the SMTP greeting by 150 ms per connection. Mailpit accepted the messages.
3. **Replace processes under load.** The first process had claimed at least
   12 requests. Each outgoing process had completed work in both queues and
   had at least two attempts open. In two-step rollouts the first replacement
   claimed at least 12 requests before the second step. In start-first runs,
   each incoming replica claimed work before its predecessor received the
   shutdown signal. Planned stops requested graceful shutdown. The crash case
   killed only the first process and let its 60-second leases expire naturally.
4. **Check outcomes.** Temporary triggers recorded the process claiming each
   attempt and the rows removed by selected cleanup statements. The harness
   checked delivery status, stored attempt intervals and recipient coverage.
   It redeemed one confirmation and one reset link from the first API over
   HTTP on a peer or replacement where available.

A rolling restart replaces one process at a time. With **stop first** the
process count went 1 → 0 → 1 or 2 → 1 → 2. With **start first** it went
1 → 2 → 1 or 2 → 3 → 2. Planned restarts with two replicas repeated the
step to replace both original processes. The crash case replaced only the
failed process.

## Observations

### Queue throughput

Each pair shows run 1 / run 2. PostgreSQL timestamps measure **drain** from
release of the 180 requests to the last recorded completion, including retries.
**Wait** runs from release to the first claim for each request and includes
polling. Each p95 column shows the slower queue's p95 in that run.

| API processes | Direct drain (s) | Aspire drain (s) | Direct p95 (s) | Aspire p95 (s) |
| --- | ---: | ---: | ---: | ---: |
| 1 steady, 2 + 1 | 13.461 / 13.587 | 13.416 / 13.397 | 12.731 / 12.842 | 12.693 / 12.659 |
| 1 steady, 4 + 2 | 7.985 / 7.910 | 8.001 / 8.048 | 7.620 / 7.538 | 7.628 / 7.659 |
| 2 steady, each 2 + 1 | 7.970 / 7.742 | 8.047 / 8.229 | 7.565 / 7.298 | 7.686 / 7.861 |
| 1 stop first | 15.696 / 15.224 | 16.155 / 16.522 | 14.801 / 14.329 | 15.247 / 15.611 |
| 1 start first | 14.096 / 13.519 | 13.836 / 13.617 | 13.203 / 12.602 | 12.926 / 12.694 |
| 2 stop first | 10.494 / 10.051 | 10.885 / 10.766 | 9.805 / 9.453 | 10.298 / 10.041 |
| 2 start first | 9.052 / 8.247 | 8.548 / 8.491 | 8.272 / 7.512 | 7.822 / 7.766 |
| 2, one crash | 63.537 / 63.188 | 63.772 / 64.103 | 8.506 / 8.321 | 8.774 / 9.041 |

At six consumers the mean drain times for one and two processes differed by
0.09 s with direct launches and 0.11 s with Aspire. For throughput alone,
try increasing the per-queue limits before adding processes. For continuity
during replacement, a second process can keep taking work.

For two replicas, starting the replacement first reduced mean drain from
**10.83 s to 8.52 s** with Aspire and from **10.27 s to 8.65 s** with direct
launches. With one replica the reductions were 2.61 s and 1.65 s respectively.
The two series ran at different times. With two runs per scenario and launch
method, we cannot isolate the overhead of Aspire or predict production latency.

### Recovery after a stop

Time starts just before signaling or terminating a process. **Next** ends
when another process claims any request. **Recovery** ends when the last
interrupted request from that stop finishes its second attempt. For two
stops, each column reports the longer interval in that run. These intervals
measure mail processing. HTTP availability needs its own test.

| API processes | Direct next (ms) | Aspire next (ms) | Direct recovery (s) | Aspire recovery (s) |
| --- | ---: | ---: | ---: | ---: |
| 1 stop first | 1978 / 1792 | 2428 / 2559 | 12.886 / 12.474 | 13.221 / 13.700 |
| 1 start first | 343 / 335 | 333 / 348 | 8.912 / 8.843 | 8.849 / 8.731 |
| 2 stop first | 165 / 162 | 153 / 168 | 7.599 / 7.320 | 8.033 / 7.880 |
| 2 start first | 92 / 85 | 130 / 63 | 3.774 / 3.389 | 3.530 / 3.262 |
| 2, one crash | 22 / 84 | 154 / 119 | 60.717 / 60.630 | 61.056 / 61.381 |

- **Planned stops.** A graceful interruption requeues the item behind older
  ready work. Replacing a single API caused three retries per run. Replacing
  both caused six in every run except the first Aspire run with overlapping
  replicas, which had five. No leases expired during planned stops.
- **Crash.** In the Aspire runs the survivor claimed other work after
  119–154 ms and the replacement made its first claim after 2.54–2.81 s.
  The three interrupted deliveries still had to wait for their 60-second
  leases to expire. Their last completion came 61.06–61.38 s after the crash.
  A separate mail host could avoid interruptions during API-only upgrades.
  Its own crashes would still require lease recovery.

### PostgreSQL load and cleanup

Starting a third API raised the observed peak from 12–14 sessions in the
two-replica steady runs to 18–19 during overlap. At default concurrency,
three running APIs can submit up to nine emails concurrently instead of six.
Include starting and retiring processes in both budgets.

We sampled `pg_stat_activity` for API processes about every 25 ms from
startup through drain. The table shows peak session counts including idle
pooled connections and peak active counts separately. Both exclude the
observer and can miss short peaks. Max wait spans both queues.

| API processes | Direct sessions | Aspire sessions | Direct active | Aspire active | Direct max wait (s) | Aspire max wait (s) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 steady, 2 + 1 | 6 / 6 | 6 / 6 | 2 / 3 | 2 / 2 | 13.280 / 13.411 | 13.241 / 13.226 |
| 1 steady, 4 + 2 | 10 / 10 | 10 / 9 | 2 / 4 | 2 / 2 | 7.805 / 7.730 | 7.819 / 7.863 |
| 2 steady, each 2 + 1 | 14 / 13 | 12 / 12 | 4 / 4 | 4 / 4 | 7.785 / 7.576 | 7.876 / 8.049 |
| 1 stop first | 6 / 6 | 6 / 6 | 2 / 2 | 3 / 2 | 15.337 / 14.871 | 15.794 / 16.161 |
| 1 start first | 13 / 12 | 13 / 12 | 3 / 1 | 3 / 3 | 13.752 / 13.165 | 13.474 / 13.246 |
| 2 stop first | 14 / 12 | 13 / 12 | 3 / 2 | 2 / 1 | 10.101 / 9.685 | 10.501 / 10.409 |
| 2 start first | 18 / 19 | 18 / 18 | 4 / 2 | 2 / 3 | 8.671 / 7.885 | 8.132 / 7.976 |
| 2, one crash | 12 / 12 | 12 / 12 | 3 / 4 | 4 / 3 | 8.928 / 8.517 | 9.021 / 9.244 |

**Cleanup.** Statement triggers counted one delete per loop on confirmation
sessions, login sessions, invitations and Quick Play tickets. Each run removed
the same 50 expired confirmation sessions and 50 expired login sessions.
There was no eligible game history. A single steady API ran four observed
statements, two empty. Two steady APIs ran eight, six empty. Replacing both
APIs ran sixteen, fourteen empty. These counts show repeated scheduling.
They do not measure the cost of all SQL, duplicate row deletion or lock waits
under game traffic.

### Delivery checks and limits

Across 32 runs Mailpit received 5,760 messages for 5,760 requests, one per
recipient in each run. Both link checks passed each time. The recorded
attempts showed no overlapping ownership. Only crashes expired leases.
Duplicates remain possible if the process loses the SMTP result after the
provider accepts a message.

The experiments compared API-hosted workers using the same binary and one
writable database. They did not measure a separate worker deployment,
mixed-version upgrades, sustained HTTP or game traffic, or provider quotas.
[PostgreSQL replication](scaling.md#postgresql-replicas) needs a separate audit.

### Aspire replica recovery

A separate local probe used a minimal ASP.NET Core service registered with
`AddDotnetProject(...).WithReplicas(2)`. Each process returned a unique ID
through the Aspire proxy. After both responded, we made one exit with code 42.
Aspire reported `Finished`.

During the next 30 seconds, the survivor answered all 183 sampled GETs and
no replacement started. After an explicit `Start` command for the failed
resource ID, the surviving ID and a new ID both responded within 0.6 s.
Sampling began after the exit event, so failures during the transition could
have gone unobserved. This single probe describes the [local AppHost](https://aspire.dev/architecture/overview/).
Test recovery and readiness on the intended deployment platform separately.

## Which work can run concurrently?

| Work | Current ownership and batch | Implication for a worker role |
| --- | --- | --- |
| [Confirmation](../../src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/ConfirmationEmailQueue.cs) and [reset](../../src/ChessRealms.Platform.Infrastructure/Identity/PasswordReset/PasswordResetEmailQueue.cs) | One due row per free consumer. A short transaction claims it with `LIMIT 1 FOR UPDATE SKIP LOCKED`, writes the attempt and commits before SMTP. | Multiple consumers and processes can share either queue. Keep independent capacity per queue. |
| [Email retention](../../src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailCleanup.cs) and [invitations](../../src/ChessRealms.Platform.Infrastructure/Games/InvitationCleanup.cs) | Bounded deletes with `SKIP LOCKED`, up to 250 and 100 rows per table respectively. | One loop per workload is a reasonable starting point. Parallel batches can help a measured backlog. Check empty passes and database cost first. |
| [Login sessions](../../src/ChessRealms.Platform.Infrastructure/Identity/Sessions/LoginSessionCleanup.cs) | Deletes up to 1,000 expired sessions in order. No explicit skip-locked claim. | Concurrent passes can target the same rows and wait. Prefer one schedule until a contention test justifies a different claim strategy. |
| [Quick Play](../../src/ChessRealms.Platform.Infrastructure/Games/QuickPlayCleanup.cs) | Handles up to 100 due offers, then retention under the same [participation lock](../../src/ChessRealms.Platform.Infrastructure/Games/PostgresGameParticipation.cs) as game starts. | More loops still serialize. Settling offers updates player eligibility and cooldowns. Preserve checks on command paths. Separate history deletion before changing its schedule. |

PostgreSQL documents [the queue-specific trade-off of skipping locked rows](https://www.postgresql.org/docs/18/sql-select.html#SQL-FOR-UPDATE-SHARE).
A busy head can be skipped. Both dispatchers recheck eligibility before SMTP.
Finalization locks the row again, reads database time after the lock and checks
the attempt number and lease. The [schema](../../src/ChessRealms.Platform.Infrastructure/Identity/Persistence/IdentityDbContext.cs)
permits one open attempt per delivery. An expired owner cannot overwrite
its successor. A process can still die after SMTP accepts a message and before
it records that fact. The [lost-result rehearsal](findings.md#smtp-runs-inside-the-delivery-transaction)
demonstrates two messages for one request in that window.

**Separate three limits.** Concurrency limits active operations. Batch size
limits rows in a database operation. A buffer holds work waiting for capacity.
PostgreSQL already holds the mail backlog. Prefetching leased rows would
consume their recovery window while they wait in memory. Keep the mail claim
size at one. For cleanup, tune batch size, interval and timeout before adding
parallel tasks. Only expose concurrency where the SQL supports it.

## Deployment choices

| Option | Who schedules and scales it | Benefit and cost |
| --- | --- | --- |
| Current API host | Each API starts independent loops and timers. | One deployment. HTTP and mail scale together. Rolling the API interrupts dispatch and repeats startup maintenance. |
| One worker host for all roles | One long-running process runs the selected loops independently of HTTP. | API-only releases can leave workers running. Scaling mail still multiplies cleanup. A single worker outage pauses every assigned role. |
| One role per deployment | Run one executable with an explicit role per process, for example confirmation or reset. Scale each deployment separately. | Independent rollout, budgets and failure isolation. More pools, monitoring, configuration and version combinations. PostgreSQL and SMTP remain shared failure domains. |
| Scheduled maintenance | An external scheduler invokes a bounded job and owns overlap, retries and missed runs. | Good candidate for expired sessions or retained history. Adds startup cost and schedule ownership. [CronJobs](https://kubernetes.io/docs/concepts/workloads/controllers/cron-jobs/#job-creation) can miss or repeat runs. Keep deletion idempotent and drain full batches within a bounded run. |

For a split, reuse the [service registration](../../src/ChessRealms.Platform.Infrastructure/Identity/DependencyInjection.cs)
and separate the bundled cleanup and queue registrations by role. Explicitly
disable a moved role in the API. Today both counts must be positive.
A [.NET worker](https://learn.microsoft.com/en-us/dotnet/core/extensions/workers)
can run one background service without a web listener.
Use the same code and deployment artifact for several roles if that simplifies
release management. Keep migrations a separate, one-shot prerequisite.

For each role configure the limits that make sense for its workload. With
fixed counts, the ceiling on simultaneous SMTP calls is the sum of counts
over all running processes. Two API replicas with defaults allow six calls.
A third during rollout allows nine. A separate deployment with two
confirmation processes at two consumers each and one reset process at one
consumer allows five, independent of API count. These are capacity examples.
A rate limit in messages per second needs separate enforcement.

[Adaptive concurrency](../proposals/adaptive-email-consumers.md) is a
[separate experiment](https://github.com/ChessRealms/Platform/issues/167).
For N identical replicas with local limits L and H, plan for N × L to N × H
consumer slots, including starting and retiring processes in the budget.
Test one scaling mechanism at a time. Several controllers reacting to the same
oldest request can overshoot together. A provider-wide hard cap needs either
a safe static allocation for every allowed rollout or shared admission control.

### Trust and operations

- A process issuing links needs the same protected, persistent
  [Data Protection key ring and application name](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview)
  (`ChessRealms.Platform`) as the API, compatible token providers, lifetimes
  and public link URLs. Treat that process as trusted to issue Identity links.
  Avoid granting cleanup jobs those keys or giving an email-only worker the
  API's JWT signing key. Recheck both link types across versions and restarts,
  including rejection with an unrelated key ring, before a real split.
- No new HTTP endpoint is needed to dispatch work. An operator can alert on
  oldest ready age and lease expiries, then inspect provider failures, stalled
  consumers and database saturation before scaling. A future per-process
  [probe](https://kubernetes.io/docs/concepts/workloads/pods/probes/) should
  have a specific action, such as restarting a stuck loop. A provider outage
  alone should not trigger repeated restarts.
- If an internal caller needs a synchronous operation on any replica, use a
  stable service name, authenticated callers, operation-specific authorization,
  timeouts and safe retry semantics. A load-balanced request reaches one
  replica. For a queue-wide pause, persist desired state observed by all
  replicas. For instance diagnostics, identify the instance in telemetry.

### When orchestration would help

On Kubernetes, [restarting a failed container](https://kubernetes.io/docs/concepts/workloads/pods/pod-lifecycle/#restart-policy)
and [rolling out a new version](https://kubernetes.io/docs/concepts/workloads/controllers/deployment/#rolling-update-deployment)
are separate operations. To test a start-first rollout, try a Deployment
with two replicas, `maxUnavailable: 0` and `maxSurge: 1`. Check readiness,
in-flight work and version compatibility during overlap. Include terminating
pods in capacity planning. The local experiment waited for a mail claim
before retiring the old API. HTTP readiness alone does not prove that a
consumer has taken work.

A [ClusterIP Service](https://kubernetes.io/docs/concepts/services-networking/service/#type-clusterip)
and [DNS](https://kubernetes.io/docs/concepts/services-networking/dns-pod-service/)
are useful only if a caller needs a network endpoint. Limit access with
[network policies](https://kubernetes.io/docs/concepts/services-networking/network-policies/)
and application authorization. For [replica autoscaling](https://kubernetes.io/docs/concepts/workloads/autoscaling/horizontal-pod-autoscale/),
queue age would need a custom or external metrics source. CPU alone can stay
low during an SMTP backlog.

[K3s](https://docs.k3s.io/) is a lightweight Kubernetes distribution and
[CNCF Sandbox project](https://www.cncf.io/projects/k3s/). Standard resources
such as Deployment, Service and CronJob can carry over between compatible
clusters. Check storage classes, ingress, load balancing and metrics adapters
against the [packaged components](https://docs.k3s.io/installation/packaged-components).
The [minimum server requirements](https://docs.k3s.io/installation/requirements)
are two cores and 2 GB of RAM before application workloads. Multiple replicas
on one machine cannot survive the loss of that machine.
[High availability with embedded etcd](https://docs.k3s.io/datastore/ha-embedded)
requires three or more server nodes. These are deployment options only.
All experiments ran without a cluster.

## Revisit the decision

Repeat under representative HTTP and game traffic with provider quotas,
a delivery wait target and a PostgreSQL connection budget. Measure command
latency and lock waits separately for [Quick Play](investigations.md#queue-contention).
Consider a split when normal API releases break a delivery objective, HTTP
scale forces unsafe SMTP concurrency even at minimum counts, or worker
resource use hurts requests. If required, compare the same rollout with a
fixed-size independent mail host before choosing per-role deployments.
Test a bounded graceful drain of in-flight submissions separately. It could
reduce requeues during planned stops but cannot shorten a live lease after
a crash. Revisit the matcher separately if [account-wide Quick Play](../proposals/account-matchmaking.md)
requires progress during API restarts.
