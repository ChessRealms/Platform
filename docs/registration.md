# Registration and email confirmation

In the web app, register with an email address, username and password. If
confirmation is required, open the link in the email, then sign in. When you
start from a private invitation, signing in returns you to it. An expired
invitation shows its closed state. For a local run with real email delivery,
see [Mailpit](#local-mailpit).

## HTTP contract

Registration accepts `email`, `username`, and `password`. ASP.NET Core Identity
validates credentials and hashes passwords. Email and username uniqueness is
case-insensitive and enforced by PostgreSQL as well as Identity validation.
Registration does not issue login access or refresh tokens.

| Endpoint | Request | Result |
| --- | --- | --- |
| `POST /api/identity/register` | JSON: `email`, `username`, `password` | 201 with `userId` and empty `errors` (plus `emailConfirmation` when confirmation is required); 400 validation errors; 409 duplicate credentials |
| `GET /api/identity/email-confirmation` | `Authorization: Bearer <sessionToken>` | 200 with session status; 401 for missing, unknown, or expired sessions |
| `POST /api/identity/email-confirmation/resend` | Same authorization header | 200 `Queued` or `EmailConfirmed`; 429 `RateLimited`; 401 invalid session |
| `GET /api/identity/confirm-email?userId=...&token=...` | Link generated for the email | 200 `EmailConfirmed` or `AlreadyConfirmed`; 400 `InvalidConfirmationToken` |

Successful registration includes:

```json
{
  "userId": "<user-guid>",
  "emailConfirmation": {
    "sessionToken": "<opaque-secret>",
    "userId": "<user-guid>",
    "expiresAt": "2026-11-18T12:30:00Z",
    "serverNow": "2026-11-18T12:00:00Z",
    "deliveryStatus": "Queued",
    "resendAvailableAt": "2026-11-18T12:01:00Z",
    "failureCode": null
  },
  "errors": []
}
```

When sign-in starts a confirmation session after verifying the password, its
confirmation metadata also includes the account's `userId`. The web app uses it
to match the email link to an invitation opened in the same browser.

The web app measures the remaining time to `expiresAt` and `resendAvailableAt`
from `serverNow`. The server enforces both deadlines.

Status/resend return `{ "code": "...", "emailConfirmation": { ... } }`.
Both `sessionToken` and `userId` are null in these responses. All valid sessions
for a user report the latest request by `CreatedAt`, even if an older send
finishes later. The public values of `deliveryStatus` are `Queued`, `Sent`,
`Failed`, `Cancelled` and `Uncertain`. A request in `Processing` appears as
`Queued`. For `Uncertain`, the page asks the user to check their inbox before
requesting another email because the server could not confirm the send.

Rate limiting preserves the latest delivery status. Recovery scheduling does
not change the request time used for `resendAvailableAt`. After confirmation,
`EmailConfirmed` takes precedence over delivery history, `resendAvailableAt`
is null and resend cannot queue another email. The recorded outcomes stay intact.
All these responses disable caching. Never log passwords, session tokens, confirmation
links, or authorization headers. Configure proxy/access logs to omit confirmation query strings.

## Persistence and processing

The `identity` schema contains `EmailConfirmationSessions` and
`EmailConfirmationDeliveries`. With auto-confirmation disabled, registration commits
the user, session, and delivery request in one transaction. A session uses 32
random bytes encoded as base64url;
only its SHA-256 hash is stored. It grants status/resend access only, not application
authentication or email confirmation. Sessions expire after 30 minutes by default.

## Email dispatch

Each API instance starts two confirmation consumers and one
[password reset](password-reset.md#delivery-and-token-handling) consumer by
default. MigrationWorker runs neither queue. Each consumer handles one row
at a time with a fresh service scope, database context and attempt timeout.
It immediately looks for another request when it finishes, even if a peer
is still sending. An empty poll or infrastructure error delays only that
consumer. Shutdown stops new claims and cancels active attempts.

Configure `Identity:EmailDelivery` at startup. Both queues use the same
timing settings and start their own timers. Each duration must be a supported timer
delay from one millisecond through 4,294,967,294 milliseconds. The host
requires `LeaseDuration > AttemptTimeout + FinalizeTimeout`. Increase the lease
when raising either timeout would reach that limit.

| Setting | Default | Applies to |
| --- | --- | --- |
| `Confirmation:Concurrency` | `2` | Confirmation consumers per API process |
| `PasswordReset:Concurrency` | `1` | Reset consumers per API process |
| `AttemptTimeout` | `00:00:30` | Claim, preparation and provider call |
| `PollDelay` | `00:00:02` | Wait after an empty poll, timeout or unexpected dispatch error |
| `FinalizeTimeout` | `00:00:05` | Separate result write limit |
| `LeaseDuration` | `00:01:00` | Ownership period for a claim |
| `MaxRecoveries` | `1` | Additional claims per delivery. Zero disables recovery. Negative values are invalid. |

Each count must be an integer from 1 to 64. The upper bound protects
startup against accidentally creating thousands of loops. Restart each API
process to change its counts. Set `Identity__EmailDelivery__Confirmation__Concurrency=1`
to retain the previous one-per-queue behavior with the default reset count.

Budget one SMTP connection per consumer. Sum both counts across **all**
running API processes, including overlapping replicas during rollout.
Two replicas with the defaults can submit six messages concurrently.
Check connection and rate limits with the provider before rollout.
These settings enforce neither a global quota nor a messages-per-second
limit. See the [load comparison](engineering-review/findings.md#email-delivery-concurrency)
for starting values and the effect on database connections.

Both queues use [delivery leases](proposals/identity-email-delivery.md#one-request-multiple-attempts).
The worker commits a claim and an attempt before SMTP, then releases the
connection. It checks the account, replacement and remaining lease before
submission. A separate transaction can save the result even
after timeout or shutdown. The write has at most `FinalizeTimeout` or the
time left on the original lease, whichever is shorter. A late result cannot
overwrite another attempt.

An interrupted transport can requeue immediately. A crash leaves the attempt
open until the lease expires. Both paths share `MaxRecoveries` and preserve
the request ID, creation time and account quota. A duplicate remains possible
after a lost reply. Sign-in and resend supersede outstanding confirmations
only when they enqueue a new request. A send already in progress may finish.
All issued links keep their 24-hour lifetime independently of session expiry
and delivery history. Share Data Protection keys across restarts and replicas.

The shared [SMTP sender](../src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/SmtpConfirmationEmailSender.cs)
makes at most one submission per call. Its [result](proposals/identity-email-delivery.md#smtp-outcomes)
distinguishes server acceptance, known non-acceptance and an unknown outcome
when the final reply is lost. `CanRecover` describes whether the transport
allows another attempt. Explicit SMTP rejections stop automatic attempts.

Both queues record `Sent` only for SMTP acceptance. Inbox delivery remains
unknown. Confirmation reports `Uncertain` when any attempt may have succeeded
and none recorded acceptance, even after a subsequent refusal. Only `Failed`
includes a public failure code, either `ProviderFailure` or
`ProviderNotConfigured`. Users can resend after the cooldown.
Infrastructure failures that roll back the transaction leave work for a later poll.

Business tests use a recording sender. A loopback SMTP server simulates
refusals and lost connections. The Mailpit tests exercise both pipelines.

Resend locks the user row before checking limits and inserting the request. Limits
apply across all sessions for that user, including failed attempts: one request per
minute and at most five in a rolling hour by default. HTTP/IP abuse limiting is a
separate deployment concern.

## Email worker startup and rollback

Run MigrationWorker before starting the API. Both queues use leases from
the first request. No configuration switch is required or supported.

For two instances, use the same Data Protection key ring and recovery
limit. Start A, check delivery with synthetic accounts, then start B.
Only run workers that enforce both queues' leases. Before upgrading from
a version that sends inside a transaction, let its queues drain and stop
all its API processes before applying migrations. Removing HTTP traffic
alone leaves workers running.

For rollback, keep the schema, keys and `MaxRecoveries` unchanged. Replace
one instance at a time with a build that supports both queues.
[2b7061d](https://github.com/ChessRealms/Platform/commit/2b7061d9ff0667fb58c8c9860cccf8b12d2320f3)
was the first such revision on `main`. That older build requires both its
[confirmation](https://github.com/ChessRealms/Platform/blob/2b7061d9ff0667fb58c8c9860cccf8b12d2320f3/docs/registration.md#email-dispatch)
and [reset](https://github.com/ChessRealms/Platform/blob/2b7061d9ff0667fb58c8c9860cccf8b12d2320f3/docs/password-reset.md#delivery-and-token-handling)
lease switches to be explicitly enabled. The
confirmation-only revision `a07823a`, earlier builds and any worker running
without leases can strand `Processing` rows or exceed the recovery limit.

With intake paused, check that open attempts, `Processing` rows and queued
recoveries with `AvailableAt` set drain in both queues. Workers skip live
leases. After expiry they record the abandoned attempt as `Unknown` and
check the persisted attempt count. At the default limit, losing attempt
two ends in `Uncertain` without a third submission. See the
[two-host rehearsal](engineering-review/findings.md#smtp-runs-inside-the-delivery-transaction).

## Email cleanup

The API runs a separate [cleanup worker](../src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailCleanupWorker.cs)
at startup and after each configured interval, even while mail is being sent.
It deletes confirmation sessions at or past `ExpiresAt`. Expiry is enforced on
read even if deletion is delayed. Both delivery queues delete only `Sent`,
`Failed`, `Cancelled` and `Uncertain` rows older than seven days. Retention starts at
`ProcessedAt`. Deleting a delivery also deletes its attempt history. Cleanup keeps rows
exactly at the cutoff, queued requests, processing requests with active or
expired leases, and unrecognized states.

Each pass has its own cancellation budget. It runs one bounded delete
per table, skipping rows locked by other transactions. A full batch in any
table triggers another pass immediately. After an error or timeout, completed
deletes stand and the worker waits for the next interval.

Configure `Identity:EmailDelivery:Cleanup` at startup. Environment variables
use `__` between segments.

| Setting | Default | Validation |
| --- | --- | --- |
| `Interval` | `00:15:00` | A supported timer delay of at least one millisecond |
| `BatchSize` | `250` | Positive row limit per table per pass |
| `BatchTimeout` | `00:00:30` | A supported timer delay of at least one millisecond for the entire pass |

## Confirmation links

The confirmation link uses a separate ASP.NET Core Identity Data Protection token,
base64url-wrapped for transport, with a 24-hour lifetime. It remains usable after the
session expires and on another device. Invalid and expired tokens share one response;
repeating a valid confirmation returns `AlreadyConfirmed`. Resending does not revoke
earlier unexpired links. Already confirmed users' pending deliveries are cancelled.

## Configuration and deployment

Configuration section: `Identity:EmailConfirmation` (environment variables use `__`).

| Setting | Default |
| --- | --- |
| `SessionLifetime` | `00:30:00` |
| `ResendCooldown` | `00:01:00` |
| `DeliveryWindow` | `01:00:00` (at most seven days; at least the cooldown) |
| `MaxDeliveriesPerWindow` | `5` |
| `ConfirmationUrl` | `https://localhost:7000/api/identity/confirm-email` |
| `AutoConfirmOnRegistration` | `false` |

`Identity:EmailConfirmation:AutoConfirmOnRegistration` can be set with standard
.NET configuration, for example
`Identity__EmailConfirmation__AutoConfirmOnRegistration=true`. It is read at
startup and may be enabled only in `Development` or `Testing`; enabling it in
another environment fails startup. When enabled, registration sets
`EmailConfirmed` on the new user and commits without a confirmation session or
email-delivery request. The 201 response omits `emailConfirmation` and does not
contain login tokens. Login remains a separate request. Existing unconfirmed
accounts are not changed or auto-confirmed on login. Disabling the setting does
not reset accounts already confirmed.

Optional SMTP configuration lives under `Identity:EmailConfirmation:Smtp`:

| Setting | Requirement |
| --- | --- |
| `Host`, `Port` | SMTP endpoint; both required when the section is present |
| `FromAddress` | Required sender mailbox |
| `Security` | `StartTls` (default), `SslOnConnect`, or `None` (Development/Testing only) |
| `Username`, `Password` | Optional pair; authentication requires TLS |

The sender is provider-neutral. Do not put credentials in source control. SMTP
configuration is validated at startup. In production, supply an HTTPS
`ConfirmationUrl`, configure a TLS-protected SMTP provider, and protect its secrets.

### Local Mailpit

AppHost keeps registration auto-confirmation enabled by default in Development. To
exercise the email workflow, set `Mailpit__Enabled=true` before starting AppHost.
This starts a pinned Mailpit container, configures the API to use its dynamically
allocated SMTP endpoint, sets auto-confirmation to `false`, and uses the API's
browser-reachable HTTPS endpoint of the Angular app for confirmation links. An explicit conflicting
`AutoConfirmOnRegistration=true` fails startup. Mailpit cannot be enabled outside
Development. The Mailpit UI URL appears in the Aspire dashboard and is bound to the
local machine; SMTP uses a dynamic host port needed by the host-based API. No relay
or persistent Mailpit volume is configured. Use only synthetic test addresses and
do not expose Mailpit publicly.

```powershell
dotnet dev-certs https --trust
$env:Mailpit__Enabled = 'true'
dotnet run --project orchestration/ChessRealms.Platform.AppHost
```

Open the `web` endpoint in the Aspire dashboard and register a test account.
The waiting page checks delivery and confirmation status while its tab is visible
and enables resend at the time returned by the API. Open the link from the Mailpit
message to confirm the address in Angular, then sign in. The API keeps its JSON
confirmation endpoint for the Angular client.

When running the API without AppHost, configure SMTP and set `ConfirmationUrl` to
the browser-reachable HTTPS URL of the frontend's `/confirm-email` route.

The Mailpit pipeline test starts its own ephemeral Mailpit and PostgreSQL containers
with Testcontainers; ordinary Identity tests use PostgreSQL and a fake sender only.
The backend CI job runs both groups without AppHost, credentials, or a live email
service. Testcontainers disposes resources normally and uses its Resource Reaper for
interrupted runs. Testcontainers pins the Resource Reaper image by digest.
AppHost and the integration tests share their image references in
[ContainerImages.cs](../build/ContainerImages.cs). To update PostgreSQL or Mailpit,
review the release and its security advisories, update the tag and multi-platform
index digest together, then run the integration and browser E2E suites.

Set `ConfirmationUrl` to the externally reachable HTTPS confirmation page before
connecting a real provider. It is configuration-owned and never built from an incoming
Host header. Apply the Identity migration through the existing migration worker.

Persist and protect ASP.NET Core Data Protection keys in deployment, sharing the key
ring across API replicas with application name `ChessRealms.Platform`. Otherwise a
restart or another replica may be unable to validate existing confirmation links.
Identity database command retries are disabled because the workflow owns transactions
and includes external delivery. Database failures in HTTP operations propagate as
server errors rather than replaying an ambiguously committed registration.

Login validates credentials before creating a confirmation session, reuses the
user-level delivery limits, and issues no JWT until email is confirmed. See
[login and JWT authentication](login.md) for configuration and response contracts.
Login also issues [rotating refresh tokens](refresh-tokens.md) for confirmed users.
