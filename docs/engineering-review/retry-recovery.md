# Where retries help

[Investigation #142](https://github.com/ChessRealms/Platform/issues/142) · [Reviewed revision c32d9ac](https://github.com/ChessRealms/Platform/tree/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30)

**Keep retries local to each operation.** Leave [EF retries disabled][db-test]
and avoid a global HTTP retry. A second attempt needs a reason to expect a
different result and a way to handle any effect of the first attempt.

## Decision matrix

Use “Never executed” only when the caller can prove it. If a write times out
or the connection drops after dispatch, the change may already be committed.

| Operation and owner | Never executed | Success possible, reply lost | Rejection or limit |
| --- | --- | --- | --- |
| State read · current view and login | Use the next poll, reconnect or manual reload. | Read the same resource with the current cursor. The [board][board] can fall back to a full snapshot. | Stop on loss of access. A [game read][game-reads] can settle the clock. |
| Confirmation resend or password reset · user | Submit once when online. | Check the inbox. No replay key exists. Another request can replace queued mail. | Respect [per-account limits][quotas-test] for each queue, by default one per minute and five per hour. |
| SMTP · worker, delivery ID and attempt | Before submission, let the [queue][confirmation-queue] recover a transport failure. | Record acceptance if known. An expired lease can lead to a duplicate. Each claim counts even if SMTP never starts. | One recovery by default. Stop on refusal, replacement or lost eligibility. |
| [Invitation][direct] or [private link][links] · creator | Reuse the original endpoint, UUIDv7 and body while fresh. | The user can replay for [10 minutes after creation][invite-window] without extending the five-minute invitation or using more quota. Otherwise check My games. | Changed input conflicts. Respect expiry and throttling. |
| [Quick Play join][join] · player | Keep the request ID and previous ticket ID. | Read current state or explicitly repeat the same body. Replay returns the current ticket for up to [10 minutes after it closes][retention]. A new key can start another search. | Read current state on 409. Wait for cooldown on 429. |
| [Move][move-store] · player, game, move and revision | Submit if still legal. | Inspect history at the intended ply. The revision guards the position. There is no replay window. | Reload the board on conflict. Never apply the move to a newer position automatically. |
| [Refresh][auth] · session coordinator | Resume explicitly if offline detection prevented dispatch. | Require sign-in. [Reusing a rotated credential][rotate] can revoke the session immediately. | Clear access on 401. Keep cross-tab coordination. |

[Unseen game request IDs][fresh] must be less than two minutes old and
at most 30 seconds ahead. Keep replay user-initiated because an earlier
request might never have arrived.

## Failure signals

Inspect the SQLSTATE on `PostgresException`, including the inner exception
of `DbUpdateException`. The database checks below used PostgreSQL 19.

| Signal | Decision and evidence |
| --- | --- |
| `40001` (serialization failure) or `40P01` (deadlock) | Restart the transaction only if all its work can safely repeat. After `40001`, retrying in the same transaction gave `25P02`. A fresh transaction succeeded. |
| `55P03` (lock unavailable) | Two NOWAIT reads failed despite `IsTransient`. The next succeeded after the lock was released. Let the worker poll again. |
| `23505` (unique violation) | Both inserts with the same key failed. Resolve the conflict. |
| `57014` (query cancelled) | Honor caller cancellation. The same slow query exceeded the same statement timeout twice. |
| Client timeout or unknown commit (`08007`) | A timeout wrapped in `NpgsqlException` gives no proof of rollback. Reconcile writes by key or stop. |
| [SMTP refusal][smtp-test] | Stop on permanent refusal. An immediate retry on 4xx could exhaust the last attempt during the same outage. Measure recovery times before considering a delay. |

## Two candidates for a bounded retry

**Mail finalization.** After SMTP acceptance and a confirmed `40001` or
`40P01`, the [confirmation][confirmation-dispatch] and [reset][reset-dispatch]
dispatchers could repeat only `FinishAsync` once in a fresh database scope.
Keep the original claim, SMTP result and [finalization deadline][final-token]
(five seconds by default or the remaining lease, whichever is shorter).
Recheck ownership. Stop on ownership loss, expiry, ambiguous commit or a
second failure. Never resubmit SMTP in this step.

**Signed-in player profile.** [Board polling][board] never retries a failed
[player lookup][player]. On a brief 503, retry only `GET /api/identity/me`
once inside the authorized callback, leaving token acquisition alone.
Wait 250 ms or the longer `Retry-After` within ten seconds total. Skip
when offline and cancel on view destruction or login change.

Neither mail queue showed a real deadlock during testing. The [API][pipeline]
has no explicit mapping from database errors to 503. Measure how often these
aborts and short profile outages occur before implementing either change.

## Controlled checks

| Scenario | Observed outcome |
| --- | --- |
| [Mailpit and PostgreSQL 19](../../tests/ChessRealms.Platform.Infrastructure.Tests/MailpitEmailPipelineTests.Finalization.cs) · inject `40001` for confirmation and `40P01` for reset after acceptance, then remove the fault | Lease recovery delivered two messages per queue. Repeating only the rolled-back finish delivered one per queue. Both paths ended in `Sent`. A crash would lose the in-memory result. |
| Temporary [Angular fixture][profile-test] · fail the profile read | Board polling alone left the board hidden. One extra GET after 503 restored it on 200. A second 503 left it hidden. No retry followed 401 or logout. |
| [Game API](../../tests/ChessRealms.Platform.Api.Tests/Games/LostResponseTests.cs) · discard successful replies | After restart, replay returned the accepted game and the original Quick Play offer with its deadline unchanged. Repeating a move after the opponent replied returned 409. History contained exactly two moves. |
| [Chromium](../../tests/ChessRealms.Platform.Identity.E2E.Tests/IdentityBrowserTests.cs) · withhold a successful refresh reply | Two tabs made one refresh request in total. Both required sign-in. |

[db-test]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/tests/ChessRealms.Platform.Infrastructure.Tests/IdentityPersistenceTests.cs#L39-L51
[board]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/cr-platform-web-app/src/app/games/game-board-sync.ts#L96-L284
[game-reads]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Application/Games/GameService.cs#L61-L114
[quotas-test]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/tests/ChessRealms.Platform.Infrastructure.Tests/MailpitEmailPipelineTests.Rollout.cs#L25-L65
[confirmation-queue]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/ConfirmationEmailQueue.cs#L41-L154
[direct]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Games/PostgresGameStore.cs#L161-L208
[links]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Games/PostgresLobbyStore.cs#L18-L50
[invite-window]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Application/Games/InvitationCreationReplay.cs
[join]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Games/PostgresQuickPlayStore.cs#L39-L94
[retention]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Application/Games/QuickPlayRetention.cs
[move-store]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Games/PostgresGameStore.cs#L220-L289
[auth]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/cr-platform-web-app/src/app/identity/auth-session.ts#L62-L182
[rotate]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Identity/Sessions/RefreshTokenService.cs#L50-L110
[fresh]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Application/Games/GameRequestId.cs
[smtp-test]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/tests/ChessRealms.Platform.Infrastructure.Tests/SmtpConfirmationEmailSenderTests.cs#L15-L72
[confirmation-dispatch]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Identity/EmailConfirmation/ConfirmationEmailDispatcher.cs#L40-L60
[reset-dispatch]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Identity/PasswordReset/PasswordResetEmailDispatcher.cs#L30-L51
[final-token]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Infrastructure/Identity/IdentityEmailDispatchBudget.cs#L14-L25
[player]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/cr-platform-web-app/src/app/games/game-board-sync.ts#L317-L323
[pipeline]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/ChessRealms.Platform.Api/Program.cs#L23-L51
[profile-test]: https://github.com/ChessRealms/Platform/blob/c32d9acfe5f22cf1999a442b3931cf77fdb2ac30/src/cr-platform-web-app/src/app/games/game-session-page.spec.ts#L34-L70
