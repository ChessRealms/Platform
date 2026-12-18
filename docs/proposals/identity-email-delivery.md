# Identity email delivery

**Status — Accepted** · [Dispatch timing](../engineering-review/findings.md#mail-dispatch) · [Cleanup timing](../engineering-review/findings.md#email-cleanup-depends-on-idle-queues) · [Transaction scope](../engineering-review/findings.md#smtp-runs-inside-the-delivery-transaction)

**On main.** Confirmation and password reset have independent
[dispatch timers](../registration.md#email-dispatch), [scheduled cleanup](../registration.md#email-cleanup)
and a shared [SMTP result contract](#smtp-outcomes). The
[expanded schema](#storage-and-query-plans) accepts legacy writes.
[Confirmation](../registration.md#email-dispatch) and
[password reset](../password-reset.md#delivery-and-token-handling) support
leased dispatch through independent switches.
With leases disabled, both dispatchers hold a PostgreSQL transaction during
SMTP. A crash after acceptance can leave the request queued for another send.

**With leases.** Commit the claim before SMTP and save the result in a
second short transaction. Keep both queues. Allow one initial attempt and,
by default, **one recovery in total** per delivery. A recoverable interruption
and an expired lease share that limit. We accept a rare duplicate to reduce
the risk of silently losing a request.

## Implementation map

[Identity email delivery #136](https://github.com/ChessRealms/Platform/issues/136)
covers both queues. Follow the issue links for progress.

| Parent | Issue | Scope |
| --- | --- | --- |
| #136 | [#137 Dispatch isolation](https://github.com/ChessRealms/Platform/issues/137) | Give each dispatch its own scope and timeout. |
| #136 | [#138 Cleanup](https://github.com/ChessRealms/Platform/issues/138) | Run retention on its own schedule under sustained traffic. |
| #136 | [#139 Leased delivery](https://github.com/ChessRealms/Platform/issues/139) | Release locks before SMTP and bound recovery across replicas. |
| #136 | [#140 Concurrency](https://github.com/ChessRealms/Platform/issues/140) | Measure and bound parallel sends per queue after #139. |
| #139 | [#149 SMTP outcomes](https://github.com/ChessRealms/Platform/issues/149) | Classify acceptance and recovery permission in the sender. |
| #139 | [#150 Storage](https://github.com/ChessRealms/Platform/issues/150) | Expand both [queues](#delivery-and-attempt-history) and add attempt tables while old writers still work. |
| #139 | [#151 Readers and cleanup](https://github.com/ChessRealms/Platform/issues/151) | Use #150 for [confirmation feedback](#public-feedback) and retention before emitting new states. |
| #139 | [#152 Worker budgets](https://github.com/ChessRealms/Platform/issues/152) | Separate the [attempt and finalization timeouts](#proposed-configuration). Can proceed alongside #150. |
| #139 | [#153 Confirmation](https://github.com/ChessRealms/Platform/issues/153) | Apply [lease ownership](#one-request-multiple-attempts) to confirmation and stop sends for confirmed accounts. |
| #139 | [#154 Password reset](https://github.com/ChessRealms/Platform/issues/154) | Apply the same ownership rules with reset eligibility, token lifetime and privacy checks. |
| #139 | [#155 Rollout](https://github.com/ChessRealms/Platform/issues/155) | Verify [activation and rollback](#retention-and-rollout) across two hosts with both dispatchers. |

Both dispatchers (#153 and #154) depend on #149–#152. Keep leased writes
disabled until compatible readers and workers are in place.

## Responsibilities

The API hosts both consumers and the cleanup worker. In the leased design
each dispatcher writes to its own delivery and attempt tables. Only the
sender talks to the provider.

```mermaid
flowchart TB
    API[Identity API] -->|Enqueue| C[(Confirmation queue)]
    API -->|Enqueue| R[(Password reset queue)]
    CW[Confirmation worker] --> CD[Confirmation dispatcher]
    RW[Reset worker] --> RD[Reset dispatcher]
    CD -->|Claim and finish| C
    RD -->|Claim and finish| R
    CD --> S[SMTP sender]
    RD --> S
    S --> P[SMTP provider]
    Cleanup[Cleanup worker] -->|Retention| C
    Cleanup -->|Retention| R
    Cleanup -->|Expiry| Sessions[(Confirmation sessions)]
```

| Component | Responsibility |
| --- | --- |
| Identity API | Commit the request, enforce account limits and validate links. A user-initiated resend creates a new delivery. |
| Confirmation worker | Run independent consumers of the confirmation queue. Skip mail for an already confirmed address. |
| Password reset worker | Run its own consumers. Recheck eligibility, the original security stamp and request age before each send. |
| Identity cleanup | Delete expired confirmation sessions and old terminal deliveries in bounded batches on its own schedule, even under sustained traffic. |

Keep the separate hosted services in the API and the opt-in
[`AddIdentityEmailWorkers` registration](../../src/ChessRealms.Platform.Infrastructure/Identity/DependencyInjection.cs).
The [worker tests](../../tests/ChessRealms.Platform.Infrastructure.Tests/IdentityEmailWorkerTests.cs)
already run these services without HTTP endpoints.

## What the two queues share

The [worker loop](../../src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailWorker.cs)
owns polling, scopes and shutdown. Each consumer awaits one dispatch at a
time with a fresh DI scope, database context and attempt timeout. Poll again
immediately after handling work. Wait after an empty poll or infrastructure
failure. Stop claiming work on shutdown.

The [SMTP sender](../../src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/SmtpConfirmationEmailSender.cs)
submits at most once per call. Keep MailKit exceptions, protocol phases and
reply codes inside the adapter. Both queues use the same result contract.

Each [dispatcher](../../src/ChessRealms.Platform.Infrastructure/Identity/IIdentityEmailDispatcher.cs)
owns its selection and completion SQL, link generation and decision to
recover. It checks ownership, account state, replacement and the remaining
budget. Keep these domain rules in their respective pipelines.

### A small contract for leased deliveries

Both delivery entities implement the read-only
[`ILeasedDelivery`](../../src/ChessRealms.Platform.Infrastructure/Identity/Persistence/ILeasedDelivery.cs)
contract.

```csharp
/// Each claim gets the next attempt number for this delivery.
internal interface ILeasedDelivery
{
    Guid Id { get; }

    /// Starts at zero. Increment once per claim and never reset it.
    int AttemptCount { get; }

    /// Set only during Processing. Ownership ends at this instant.
    DateTimeOffset? LeaseUntil { get; }
}
```

The pair `(DeliveryId, AttemptNumber)` identifies a lease in its queue.
The worker keeps the number returned by its committed claim. On reclaim
the delivery ID stays fixed and `AttemptCount` advances. Never reuse a
committed number, even after a restart. No separate lease UUID or
reference from the delivery back to an attempt is needed.

`LeaseUntil` belongs only to the delivery. It remains set on an expired
`Processing` row until the dispatcher resolves it. Clearing the deadline
leaves `AttemptCount` intact.

| Entity implementing the contract | Data and policy owned by that queue |
| --- | --- |
| `ConfirmationEmailDelivery` | Confirmation status, safe failure codes and the latest request visible across confirmation sessions. |
| `PasswordResetEmailDelivery` | The original `SecurityStamp`, the request age limit and a generic public response. |

Shared ownership tests can use `ILeasedDelivery`. Leave queue selection
and conditional writes in each dispatcher or its persistence code. Only
the database can establish whether the caller still owns a row.

## Delivery and attempt history

| Current request | History of its processing attempts |
| --- | --- |
| `EmailConfirmationDeliveries` | `EmailConfirmationDeliveryAttempts` |
| `PasswordResetEmailDeliveries` | `PasswordResetEmailDeliveryAttempts` |

Each queue has its own copy of the relationship below. The diagram shows
the common fields. Reason names are illustrative. Confirmation keeps its
public failure code mapping and reset keeps its original security stamp.

![One delivery owns zero or more attempts. DeliveryId and AttemptNumber form the attempt key. Only the delivery holds LeaseUntil.](identity-email-delivery.svg)

Each request that passes the account checks and limits creates one delivery.
An eligible manual resend creates a new delivery. Recovery adds an attempt
to the same delivery and consumes no additional account quota. Confirmation
sessions identify the account independently. Use the delivery row for queue
selection and public status. Consult attempt history when determining the
[terminal outcome](#terminal-outcomes).

Use `(DeliveryId, AttemptNumber)` as the primary key of each attempt table.
`DeliveryId` is a foreign key to the corresponding delivery. Allow at most
one open attempt per delivery with a unique index on `DeliveryId` where
`FinishedAt IS NULL`.

`StartedAt` records the claim. To find the latest recorded start, look up
the attempt by delivery ID and current `AttemptCount`. Queue selection uses
the delivery row alone. A claim counts even if the worker stops before SMTP.

`FinishedAt` records when the system closes the attempt with an outcome
and a safe reason. For an abandoned attempt this is when recovery records
the expiry. The exact time the worker stopped and whether SMTP accepted
the message can remain unknown.

For example, if a lease expires at 12:01 and recovery runs at 12:03,
the old attempt closes at 12:03 with reason `LeaseExpired`. Its elapsed
time includes the recovery delay. Measure SMTP latency separately.

### Storage and query plans

The [#150 migration](../../src/ChessRealms.Platform.Infrastructure/Identity/Persistence/Migrations/20261218062216_EmailDeliveryLeases.cs) adds
`AttemptCount` with a database default of zero. A trigger rejects decreases.
The other new delivery fields default to null. Existing statuses, public
failure codes and security stamps stay intact. No attempts are inferred.
Check constraints restrict outcomes and reasons to application codes.
An open attempt has no outcome or reason. Closing it requires an outcome.

The migration retains the `(Status, CreatedAt)` index for current dispatchers
and `(UserId, CreatedAt)` for account lookups. Both queues add three partial
B-tree indexes. The expression indexes are defined in migration SQL.

| Candidates | Index keys in scan order | Predicate |
| --- | --- | --- |
| Queued | `COALESCE(AvailableAt, CreatedAt), Id` | `Status = 'Queued'` |
| Expired leases | `LeaseUntil, Id` | `Status = 'Processing'` |
| Retention | `COALESCE(ProcessedAt, CreatedAt), Id` | `Status IN ('Sent', 'Failed', 'Cancelled', 'Uncertain')` |

On PostgreSQL 18.3, [the backlog test](../../tests/ChessRealms.Platform.Infrastructure.Tests/EmailDeliverySchemaTests.cs)
loaded 50,000 rows per queue (20,000 queued, 10,000 processing and 20,000
sent), ran `ANALYZE` and inspected each path separately with
`EXPLAIN (ANALYZE, BUFFERS)`. All six queries used the matching index scan
without a sort. Each fetched two rows with tied times in ID order using
`FOR UPDATE SKIP LOCKED`. The cleanup query covers all four terminal statuses,
including `Uncertain`.
These checks do not measure a future combined claim query.

To print the plans after building the solution, run

```shell
dotnet test tests/ChessRealms.Platform.Infrastructure.Tests --no-build --no-restore --filter FullyQualifiedName~BacklogQueriesOrderByEffectiveTimeThenId --logger "console;verbosity=detailed"
```

## Queue order

In each queue, select the oldest available unlocked row. Filter and order
by the **same** availability time, then by delivery ID for ties. A row is
due when its availability time is at or before the database clock.

| Candidate | Availability time |
| --- | --- |
| New or legacy `Queued` request | `CreatedAt` |
| `Queued` again after a recorded interruption | `AvailableAt` |
| Abandoned `Processing` request | `LeaseUntil` |

Store nullable `AvailableAt` on the delivery. Use
`COALESCE(AvailableAt, CreatedAt)` for queued rows. Set `AvailableAt` to
database time when returning work to the queue. Clear it on claim or
terminal completion. Preserve `CreatedAt` for quotas, request age and the
latest-request view. The public resend deadline is independent of queue order.

For example, A was created at 12:00:00. B arrives at 12:00:10, a lease
for C expires at 12:00:20 and A re-enters the queue at 12:00:30. If all
three are available and unlocked, claim **B → C → A**. With
[`SKIP LOCKED`](https://www.postgresql.org/docs/current/sql-select.html#SQL-FOR-UPDATE-SHARE),
another consumer can skip a locked row. Completion order may differ.

Include expired leases even when superseded or out of recoveries. The
dispatcher must close abandoned work even when no further send is allowed.

## Replacing an outstanding delivery

Serialize enqueue for the account. In the transaction that inserts a new
delivery, set a nullable `SupersededByDeliveryId` on outstanding deliveries
for that account in the same queue. Set the marker only if it is null.
If B replaces A and C replaces B, keep A → B → C. Leave terminal rows
unchanged.

Apply this rule to confirmation enqueued during sign-in as well as manual
resend and new reset requests. A new session without a delivery, a throttled
request, a generic reset response without an insert, a rollback or a recovery
attempt leaves the prior request alone.

| Older delivery at replacement | Behavior |
| --- | --- |
| Queued with no possibility of prior acceptance | Close as `Cancelled` with reason `Superseded`. |
| Queued for recovery after possible acceptance | Close as `Uncertain` with reason `Superseded`. |
| Claimed but still before the last eligibility check | Skip SMTP if the replacement is visible. Close the attempt under the existing ownership rules. |
| Past the last eligibility check | The send may still complete. A valid owner records the result. Never start another attempt for the older request. |
| Abandoned with possible SMTP acceptance | Close the expired attempt and record `Uncertain` without sending again. |

Keep existing links valid under their original rules and count both requests
toward account limits. A failed replacement does not reactivate older work.
Keep the ID as a historical value without a self-referencing foreign key.
The newer row may be cleaned up first. Its removal must neither erase the
replacement marker nor make the older row eligible again.

## One request, multiple attempts

The diagram follows one delivery in leased mode. Its final status depends
on the [entire attempt history](#terminal-outcomes). For example, a refusal
after a lost final reply leaves the delivery `Uncertain`.

```mermaid
stateDiagram-v2
    state finish <<choice>>
    [*] --> Queued
    Queued --> Processing : Commit claim
    Processing --> Queued : Recovery allowed
    Processing --> Processing : Reclaim after expiry
    Queued --> finish : Obsolete before claim
    Processing --> finish : Complete or stop recovery
    finish --> Sent : Recorded acceptance
    finish --> Uncertain : Possible acceptance only
    finish --> Cancelled : Obsolete and never accepted
    finish --> Failed : All submissions refused or failed before sending
```

Expiry alone leaves the row in `Processing`. The next dispatcher closes
the abandoned attempt under lock before reclaiming or finishing the delivery.

1. **Claim.** In a short transaction, select one row in [queue order](#queue-order)
   with `FOR UPDATE SKIP LOCKED`. On lease expiry, close the abandoned
   attempt as `Unknown` with reason `LeaseExpired`. For every candidate,
   recheck eligibility, replacement and the [recovery limit](#recovery-and-link-validity).
   If no further send is allowed, finish without incrementing the counter.
   Otherwise increment `AttemptCount`, set `Processing`, clear `AvailableAt`
   and assign `LeaseUntil`. Insert the attempt with the new count as
   `AttemptNumber`. Commit both changes before contacting the provider.
2. **Send.** Recheck eligibility, replacement and remaining lease time. Generate the
   Identity link just before sending. Release the database connection while
   awaiting SMTP. Keep the original delivery ID across attempts. Use that ID
   for deduplication if a future provider supports it.
3. **Finish.** In a separate, bounded transaction, check the locked delivery
   against the original claim. Require the same delivery ID, `Processing`,
   `AttemptCount == claimedAttemptNumber` and database time strictly before
   `LeaseUntil`. Read the clock after acquiring the lock, including after
   a wait. A late worker cannot write even if nobody has reclaimed
   the delivery yet. A replacement lease cannot authorize the old worker
   even if its new deadline is in the future. Update the delivery and close
   its matching open attempt atomically. Roll back if either write fails to
   affect exactly one row. Clear `LeaseUntil` and either requeue or record
   a terminal outcome. Give this transaction its own timeout so an expired
   send token cannot cancel it immediately.

A lease protects database writes. SMTP may still accept a message from a
worker that lost its lease. Two requests for one account also have different
row locks. Preserve the latest-request view by creation time even when an
older request finishes last.

## SMTP outcomes

[#156](https://github.com/ChessRealms/Platform/pull/156) implemented the
sender contract for #149. [`EmailSendResult`](../../src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/EmailSendResult.cs)
reports `Acceptance` for this submission and an optional safe `Failure` code.
`CanRecover` is true only for `TransportInterrupted`. The sender never
retries. [Loopback tests](../../tests/ChessRealms.Platform.Infrastructure.Tests/SmtpConfirmationEmailSenderTests.cs)
cover refusals, lost replies and caller cancellation.

Both [legacy dispatchers](../registration.md#email-dispatch) store `Sent`
for `Accepted` and `Failed` for both `NotAccepted` and `Unknown`. Caller
cancellation propagates to the dispatcher. A rollback leaves the row queued.
Both leased dispatchers use `CanRecover` together with eligibility,
ownership and the [remaining budget](#recovery-and-link-validity).

| Evidence for this submission | Acceptance | CanRecover |
| --- | --- | --- |
| Final positive reply, even if the connection subsequently closes | `Accepted` | No |
| Missing configuration, invalid credentials or an invalid address | `NotAccepted` | No |
| Explicit permanent rejection (5xx) | `NotAccepted` | No |
| Explicit temporary rejection (4xx) | `NotAccepted` | No |
| Timeout or connection loss known to precede submission | `NotAccepted` | Yes |
| Submission may have succeeded but the final reply was lost | `Unknown` | Yes |

A successful connection or recipient check is insufficient evidence of
message acceptance. Use the [final SMTP reply](https://www.rfc-editor.org/rfc/rfc5321.html#section-4.2.5).
If the adapter cannot establish whether the server accepted the submission,
preserve uncertainty. Keep [temporary and permanent rejections](https://www.rfc-editor.org/rfc/rfc5321.html#section-4.2.1)
distinct in safe failure codes. Automatic retries for explicit rejections
remain outside #139. [Investigation #142](https://github.com/ChessRealms/Platform/issues/142)
covers broader retry policy.

## Recovery and link validity

`MaxRecoveries` counts **additional claims per delivery** across all
consumers and restarts. Every committed claim counts, even if the worker
stops before SMTP. With the default `MaxRecoveries = 1`, at most two
attempts can start. Zero permits only the initial claim. After a claim,
another is within budget only while `AttemptCount <= MaxRecoveries`.
Closing an attempt or requeuing its delivery never increments the counter.

| What the dispatcher knows | Action |
| --- | --- |
| It has a result and still owns the lease | Close the attempt. Requeue only when `CanRecover` is true, budget remains, the request is eligible and no newer request supersedes it. Set `Queued`, stamp `AvailableAt` and clear the lease in the same transaction. No extra delay. |
| Timeout or shutdown interrupted work before submission and ownership is still valid | Record known non-acceptance and apply the same recovery limit and eligibility checks. Stop taking new work during shutdown. |
| No finalization was committed | Leave the open attempt to lease expiry. Under lock, close it and either claim again or finish the delivery. A missing result leaves acceptance unknown, even if the process had observed success. |
| The ownership check fails or commit acknowledgement is lost | Never resend from the stale call. The next poll follows persisted state. |

Recheck eligibility on every claim and before SMTP. Stop confirmation sends
once the address is confirmed. For reset, recheck the configured URL, confirmed
account, original security stamp and request age. A reset request expires
30 minutes after creation. A requeue never extends this window.

### Terminal outcomes

Apply the following rules in order once no more sends will start. Inspect
all attempts of this delivery. Preserve their individual outcomes.

| Evidence | Delivery status |
| --- | --- |
| Any recorded acceptance | `Sent` (SMTP accepted the message, inbox delivery is unknown) |
| No acceptance recorded and any attempt might have succeeded | `Uncertain` |
| No possible acceptance and work was cancelled as obsolete | `Cancelled` |
| All submissions failed with known non-acceptance | `Failed` |

On terminal completion set `ProcessedAt`, record a safe reason where
applicable and clear both `AvailableAt` and `LeaseUntil`.

### Recovery examples

Each row uses the default budget. A user-initiated resend is a new delivery.

| First attempt | Next event | Result for the original delivery |
| --- | --- | --- |
| Connection timeout before submission | Second attempt also times out before submission | `Failed` |
| Final reply lost | Second attempt accepted | `Sent` |
| Final reply lost | Second attempt explicitly rejected | `Uncertain` |
| Final reply lost | A new delivery supersedes the queued recovery | `Uncertain`, no second claim |
| Worker disappears after claiming | Recovery loses its final reply | `Uncertain`, no third claim |
| Known timeout before submission | Recovery worker disappears | `Uncertain` at expiry, no third claim |

### Link validity

Validate the **first** link even if the worker died before recording `Sent`.
[Confirmation sessions](../registration.md#persistence-and-processing) grant
status and resend access. Their expiry is independent of link validity.
Preserve the 24-hour confirmation link and [30-minute reset link](../password-reset.md#delivery-and-token-handling)
lifetimes from issuance. Successful password reset
rotates the security stamp, invalidating other outstanding reset links.
Keep generated tokens, message bodies, addresses and raw provider errors
out of attempt history and diagnostics. Keep lease details internal.

### Public feedback

For confirmation polling, project internal `Processing` as `Queued`.
When automatic attempts have stopped and acceptance is still unknown, return
`Uncertain` for the latest request. The check-email page should say
“We couldn’t confirm whether the email was sent. Check your inbox before
requesting another email.” Keep the server's resend deadline and limits.

Show a confirmed account as confirmed regardless of delivery history. Using
a link does not identify which attempt succeeded. Preserve the recorded
outcomes. Keep reset requests generic (`202` for eligible and ineligible
accounts). Do not expose delivery status in the reset response.

## Proposed configuration

The host validates the [dispatch settings](../registration.md#email-dispatch)
under `Identity:EmailDelivery` at startup. Each queue has one consumer per
API instance and its own `PollDelay` timer. [Cleanup](../registration.md#email-cleanup)
has a separate schedule. Legacy dispatch uses the attempt token through
commit. The [dispatch budget](../../src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailDispatchBudget.cs)
provides a separate finalization token for leased writes, capped by the
original claim's expiry. The concurrency settings remain proposed for #140.

| Setting | Initial value | Scope and purpose |
| --- | --- | --- |
| `AttemptTimeout` | `00:00:30` | Existing budget. In leased mode it covers the claim, preparation and SMTP call. |
| `FinalizeTimeout` | `00:00:05` | #139 bounds the result write independently of the send token. |
| `LeaseDuration` | `00:01:00` | #139 allows time for cancellation and persisting the result. |
| `MaxRecoveries` | `1` | #139 allows one additional claim after interruption or ownership loss. |
| `Confirmation:Concurrency` | `2` | #140 allows another registration to progress during a slow send. |
| `PasswordReset:Concurrency` | `1` | #140 reserves an independent consumer for reset mail. |

For example, `Identity__EmailDelivery__PasswordReset__Concurrency=2` would
allow two reset consumers per process. Reject nonpositive durations, batch
sizes and concurrency, negative recovery limits and leases no longer than
`AttemptTimeout + FinalizeTimeout`. Check the remaining budget before sending.
Never extend a lease implicitly through a late result write.

Keep one consumer per queue per process for #139. With the proposed #140
limits, two replicas could attempt six sends concurrently.
Compare oldest queued age, throughput, SMTP duration, pool usage, expired
leases and provider limits before increasing concurrency. Use aggregate
measurements without account or delivery identifiers.

## Retention and rollout

Delete sessions once expired. Keep deliveries with a [terminal outcome](#terminal-outcomes)
and their attempts for seven days from `ProcessedAt`. Delete attempts with
their parent. Preserve every row needed by a live rate-limit window. Keep
queued, processing and unrecognized states, including expired leases.
Coordinate cleanup across replicas and make repeated batches safe.

When `ProcessedAt` is null, use `CreatedAt` for both the cutoff and ordering.
This preserves the previous seven-day window for historical rows and for
deliveries completed by older replicas after migration. A long-queued request
can therefore qualify immediately after legacy completion. Its completion
time is unknown. Keep rows exactly at the cutoff. Cleanup recognizes
`Sent`, `Failed`, `Cancelled` and `Uncertain` before leased writes are enabled.

Use a rolling deployment. Each step must be safe while replicas are replaced.

1. **Expand.** Create the [EF Core migration](../../README.md#add-a-migration)
   for `IdentityDbContext` with the schema implementation. Apply it through
   MigrationWorker. Old writers must still be able to enqueue and complete
   work. Preserve historical outcomes without inventing attempt records.
   Handle rows completed during the transition.
2. **Prepare.** Deploy compatible readers, cleanup and recovery support
   before emitting new states. Verify mixed versions with leased writes
   disabled. Keep both queues operational.
3. **Activate.** Enable leased writes only after incompatible replicas have
   drained. Verify the replacement rules for the existing backlog. Exercise
   two hosts, a late completion and a restart after SMTP acceptance. Verify
   the first link using shared Data Protection keys.
4. **Roll back safely.** Rehearse returning to a version that can finish or
   recover outstanding leases and enforce the budget on requeued work.
   A legacy worker can strand `Processing` rows and take `Queued` recoveries
   without checking their history. Retire compatibility code only after
   the rollback window closes.

## Implementation checks

- Verify the [recovery examples](#recovery-examples) in each queue with
  independent PostgreSQL clients. Test limits of zero and one, tied
  timestamps, locked rows, shutdown, late writes and failed finalization.
- During the schema change, verify the `CreatedAt` fallback for legacy rows
  without `ProcessedAt`. Check old writers, cleanup
  in either order and both queue plans under backlog.
- During rollout, document the activation control and oldest compatible
  rollback version. Verify both queues with outstanding leases before
  raising concurrency in [#140](https://github.com/ChessRealms/Platform/issues/140).

[Worker hosting](../engineering-review/investigations.md#background-service-hosting)
([#141](https://github.com/ChessRealms/Platform/issues/141)) and
[retry policy across Platform](../engineering-review/investigations.md#retry-policy-by-operation)
([#142](https://github.com/ChessRealms/Platform/issues/142)) remain independent
investigations. Neither blocks #139.
