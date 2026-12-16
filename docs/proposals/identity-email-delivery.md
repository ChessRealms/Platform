# Identity email delivery

**Status — Accepted** · [Dispatch timing](../engineering-review/findings.md#mail-dispatch) · [Cleanup timing](../engineering-review/findings.md#email-cleanup-depends-on-idle-queues) · [Transaction scope](../engineering-review/findings.md#smtp-runs-inside-the-delivery-transaction)

Confirmation and password reset must progress independently. Keep both
PostgreSQL queues, release the database connection during SMTP and recover
an interrupted send a bounded number of times. A rare duplicate is preferable
to silently losing a request. [Feature #136](https://github.com/ChessRealms/Platform/issues/136)
tracks implementation. See [scheduled cleanup](../registration.md#email-cleanup)
for the current retention rules.

## Responsibilities

| Component | Responsibility |
| --- | --- |
| Identity API | Commit the request, enforce account limits and validate links. A user-initiated resend creates a new delivery. |
| Confirmation worker | Run independent consumers of the confirmation queue. Skip mail for an already confirmed address. |
| Password reset worker | Run its own consumers. Recheck eligibility, the original security stamp and request age before each send. |
| Identity cleanup | Delete expired confirmation sessions and old terminal deliveries in bounded batches on its own schedule, even under sustained traffic. |

Start with separate hosted services in the existing API. Each consumer
awaits one dispatch at a time with a fresh DI scope, database context and
cancellation budget. It immediately takes more work when available. Empty
polls and infrastructure failures wait before polling again. A slow attempt
never holds up a batch of peers. On shutdown stop claiming work, signal each
consumer and leave interrupted work recoverable.

## One request, multiple attempts

1. **Claim.** In a short transaction, select one eligible row with
   `FOR UPDATE SKIP LOCKED`. Include queued work and abandoned attempts.
   Record `Processing`, a fresh `LeaseId`, `LeaseUntil`, `LastAttemptAt` and an
   incremented `AttemptCount`. Commit before contacting the provider.
2. **Send.** Check current eligibility and remaining lease time. Generate the
   Identity link just before sending. Release the database connection while
   awaiting SMTP. Keep the original delivery ID across attempts. Use that ID
   for deduplication if a future provider supports it.
3. **Finish.** In a separate, bounded write, require the same delivery ID,
   `Processing`, matching lease ID and an unexpired lease. Use the database
   clock for ownership checks. At the deadline the previous owner loses the
   right to write. A stale completion changes zero rows. Record `ProcessedAt`,
   the outcome and a safe failure code where applicable. Clear the lease.

A lease protects database writes. SMTP may still accept a message from a
worker that lost its lease. Two requests for one account also have different
row locks. Preserve the latest-request view by creation time even when an
older request finishes last.

## Recovery and link validity

| Event | Expected outcome |
| --- | --- |
| SMTP acknowledges acceptance | Mark `Sent`. Inbox delivery remains outside the worker's knowledge. |
| The provider explicitly rejects the send or is unconfigured | Record `Failed`. Keep the existing user cooldown. |
| A worker disappears before recording an outcome | At lease expiry, recheck eligibility and the recovery limit under the row lock. An eligible recovery keeps the same delivery ID and consumes no additional user quota. |
| A confirmation is no longer needed, or a reset is stale | Cancel the obsolete work without another send. A reset request expires 30 minutes after creation even if recovery began later. |
| Acceptance is uncertain and the recovery limit is exhausted | Stop automatic sends. Record a terminal uncertain outcome. Let the user request another link under the existing limits. |

Validate the **first** link even if the worker died before recording `Sent`.
[Confirmation sessions](../registration.md#persistence-and-processing) grant
status and resend access. Their expiry is independent of link validity.
Preserve the 24-hour confirmation link and [30-minute reset link](../password-reset.md#delivery-and-token-handling)
lifetimes from issuance. Successful password reset
rotates the security stamp, invalidating other outstanding reset links.
Store no generated tokens, message bodies or raw provider errors in history.

Keep reset requests generic (`202` for eligible and ineligible accounts).
Project internal `Processing` as `Queued` for confirmation polling. Before
shipping recovery, specify and test how the API and check-email page convey
an uncertain outcome without claiming that delivery definitely failed.

## Proposed configuration

The dispatch keys below are proposed under `Identity:EmailDelivery`. Read
them at startup so changes require only configuration and a restart. The
[cleanup settings](../registration.md#email-cleanup) have their own schedule
and batch limit under the same section.

| Setting | Initial value | Reason |
| --- | --- | --- |
| `Confirmation:Concurrency` | `2` | Allow another registration to progress during one slow send. |
| `PasswordReset:Concurrency` | `1` | Reserve an independent consumer for recovery mail. |
| `AttemptTimeout` | `00:00:30` | Give each attempt the full former shared budget. |
| `LeaseDuration` | `00:01:00` | Allow time for cancellation and persisting the result. |
| `FinalizeTimeout` | `00:00:05` | Bound the result write independently of the send token. |
| `MaxLeaseRecoveries` | `1` | Permit one additional attempt after ownership loss. |
| `PollDelay` | `00:00:02` | Keep the current idle interval initially. |

For example, `Identity__EmailDelivery__PasswordReset__Concurrency=2` would
allow two reset consumers per process. Reject nonpositive durations, batch
sizes and concurrency, negative recovery limits and leases no longer than
`AttemptTimeout + FinalizeTimeout`. Check the remaining budget before sending.
Never extend a lease implicitly through a late result write.

Two replicas at the initial settings can attempt six sends concurrently.
Compare oldest queued age, throughput, SMTP duration, pool usage, expired
leases and provider limits before increasing concurrency. Use aggregate
measurements without account or delivery identifiers.

## Retention and rollout

Delete sessions once expired. Retain terminal deliveries for seven days
from completion and preserve every row needed by a live rate-limit window.
Use an explicit list of terminal outcomes. Keep queued and processing rows,
including expired leases, for dispatch recovery. Coordinate cleanup across
replicas and make repeated batches safe.

Isolate the queues and schedule cleanup first. Before enabling leases, migrate
existing rows, define a fallback for historical completion times and upgrade
all readers and cleanup workers. Older cleanup treats every non-queued status
as removable after seven days. Test mixed versions and rollback before
activating the new state. Increase parallelism only after verifying concurrent
claims, stale completions and recovery after SMTP acceptance with two replicas.

[Worker hosting](../engineering-review/investigations.md#background-service-hosting)
and [retry policy across Platform](../engineering-review/investigations.md#retry-policy-by-operation)
remain independent investigations. Neither blocks queue isolation.
