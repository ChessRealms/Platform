# Quick Play cooldown

**Status — Accepted**

[Issue #105](https://github.com/ChessRealms/Platform/issues/105) records this
policy for the unrated Quick Play queue. The
[ready-check contract](quick-play-match-confirmation.md#search-and-offer-transitions)
defines offer resolution. See the [matchmaking feature map](../feature-map/matchmaking.md)
for shipped behavior.

## What counts

An explicit decline and a missed response each contribute one outcome. Count at
most one outcome per account and offer, using the server's authoritative state.

| Event | Cooldown outcome |
| --- | --- |
| The server records **Decline and leave**. | Count one decline at the time it commits. If both players decline concurrently, count the second only when the server honors it against the search restored from that offer. |
| An eligible player leaves a valid offer unanswered until its 20-second deadline. | Count one miss at the original deadline, even if the server resolves expiry later. If both leave the offer unanswered, each gets one miss. |
| The opponent declines or misses the offer after this player accepts. | The accepted player receives no outcome and resumes search with their original priority. When an opponent's decline closes the offer before this player answers, that closure also gives this player no outcome. |
| A player cancels a search, stops sending heartbeats, or disconnects. | The action itself contributes no outcome. An unanswered valid offer still counts as a miss at its deadline unless a service failure prevents reliable attribution. |
| The server validates an acceptance before the deadline under the ready-check lock, and the game-start transaction fails. | Treat the result as a service failure for cooldown purposes. The acceptance may need to be retried under the ready-check contract. Give the player no miss for that offer. |
| A request is a duplicate, references an old offer, or loses a race with an already finalized response. | Use the recorded result for that account and offer. A rejected or stale action adds no outcome. |

## Threshold and admission

At each qualifying outcome, count the account's unspent outcomes from the past
ten minutes. An outcome drops out at exactly ten minutes of age. When the count
reaches three, the server starts a 60-second cooldown at the time it applies
the decision and consumes the outcomes that triggered it. Only outcomes at or
after the cooldown deadline contribute to the next cooldown. Every cooldown
lasts 60 seconds.

The server serializes the cooldown decision with admission to the queue and
checks its clock after obtaining exclusive access. Before `cooldownUntil`, a
new search returns `429 QuickPlayCooldown` with the absolute UTC deadline and
`Retry-After` in whole seconds rounded up. Rejected joins leave the deadline in
place. At `cooldownUntil`, the usual admission rules apply.

Only the creation of a new Quick Play search is restricted. Players can read
their state, recover existing requests, and access their games and invitations.
The state read exposes the deadline while the cooldown is active, including
when there is no retained ticket. The web app shows the remaining time using
server time. At expiry it enables **Find game** and waits for the player to
start a new search.

## Retained state

Use shared server-side state keyed by account. Keep the outcome type and
effective time with a deduplication key of `(accountId, offerId)`. Keep the key
through its ten-minute window even after the outcome is consumed. Process
insertion, counting, consumption, and the cooldown update atomically across API
instances. Drop expired outcomes and deduplication keys. Keep `cooldownUntil`
until ten minutes after expiry to filter delayed outcomes from before the
deadline. This retention only affects counting. Admission resumes at the
deadline.

Keep enough evidence to recognize an on-time acceptance even if the game-start
transaction rolls back. The evidence must survive that rollback until the offer
is resolved. If a service failure leaves the server unable to attribute a miss
reliably, give the player no outcome for it. The cooldown can be enforced using
this bounded state independently of Quick Play ticket and offer recovery.

## Verification examples

| Scenario | Expected result |
| --- | --- |
| The same account declines at 12:00, 12:03, and 12:07. | The third decline triggers cooldown until 12:08. A join before 12:08 returns `429`, and at 12:08 the player can start a search under the usual rules. A later cooldown requires three new outcomes. |
| The account has two recent declines and leaves a valid offer unanswered. | Its miss is the third outcome. An opponent who accepted keeps their queue priority and receives no outcome. Retrying expiry processing across two API instances counts the miss once. |
| The server validates the second acceptance before the deadline, but the transaction fails. | Retrying follows the ready-check contract. If the offer expires after the failure, neither player gets a miss for their on-time acceptance. |
| Qualifying outcomes occur at 12:00, 12:04, and 12:10. | The first is outside the window at 12:10. The count is two, so the player can start a new search. |
