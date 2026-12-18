# Adaptive email consumers

**Status — Discussion** · Optional experiment beyond [fixed concurrency](identity-email-delivery.md#proposed-configuration)

## When would this help?

A quiet queue with eight consumers can perform eight empty polls every two
seconds per API process. One consumer would do less idle database work, but
a burst could then leave a player waiting behind a slow SMTP submission.
An adaptive pool could keep one consumer ready and add others only while
a backlog persists.

The [fixed pool measurements](../engineering-review/findings.md#email-delivery-concurrency)
cover a single burst. They do not establish a need for automatic scaling.
Keep fixed counts as the default. The settings below are experimental
and have no effect on the current API.

## A possible experiment

Give each queue a supervisor with its own minimum and maximum. Reuse the
existing [consumer loop](../../src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailWorker.cs)
and [lease rules](identity-email-delivery.md#one-request-multiple-attempts).
Keep pending work in PostgreSQL. A consumer claims a single row only when
it has capacity to send.

| Signal | Example policy for one queue in one process |
| --- | --- |
| Startup | Start one consumer. Set a maximum of four for this experiment. |
| Sustained backlog | Every five seconds, sample the oldest **due** unlocked work, including expired leases. If it has waited over ten seconds for two samples and all consumers are busy, add one consumer. |
| Provider or database pressure | Pause growth on throttling, pool saturation or rising lease expiries. Reduce the target by one if pressure persists. Preserve the existing retry policy. |
| Quiet queue | After a minute of empty polls, retire one idle consumer. Keep at least one running. |
| Shutdown | Stop the supervisor before cancelling all attempts. Await every consumer, including any already retiring. Keep the independent finalization deadline. |

For example, if three consumers are sending when the target drops to two,
mark one to retire before its next claim. Let its send finish. Count it
toward the maximum until it exits, even if demand rises again. Serialize
target changes, observe faults and remove finished tasks from the supervisor's
active set. A single startup call to `Task.WhenAll` would miss later additions.

## Limits across replicas

Every replica sees the same backlog. Stagger sampling and allow a cooldown
between changes to reduce simultaneous reactions. Size the sum of both
queue maxima across the largest planned replica count, including rolling
deployments, against the provider's available connection budget. A strict
global rate limit would require separate coordination. Keep reset capacity
available during confirmation bursts.

## How to decide

Replay the same idle, burst, sustained traffic and slow-provider periods
with fixed limits of one and four, then with the adaptive range of one to
four. Repeat with two hosts, a rolling restart and an interrupted result
write. Include the supervisor's own queries in the database cost.

Compare empty polls, oldest ready age, p95 wait, throughput, SMTP duration,
peak checked-out connections, expired leases and consumer starts and stops.
Record aggregates only. Verify bounds with gated sends and a controlled
clock, including a target decrease during an active send and shutdown while
a new consumer starts. Recheck link validity, quotas and stale writes.

Keep fixed concurrency if a tuned fixed count meets the wait target at
similar database cost, or if the adaptive pool oscillates or increases
provider failures. Revisit the deployment assumptions alongside
[background service hosting](../engineering-review/investigations.md#background-service-hosting).
