# Retention for invitations and private lobby links

**Status — Accepted**

This policy defines the expected web and API behavior for direct invitations
and private lobby links. The [invitations feature map](../feature-map/invitations-and-lobbies.md)
describes the shipped behavior. [Issue #104](https://github.com/ChessRealms/Platform/issues/104)
records this decision.

## Closed invitations

The server allows a new game to start before the invitation's original five-minute
deadline. Opening an invitation or retrying creation keeps that deadline in place.

Show invitations that closed without starting a game in **Closed invitations**
for 24 hours. For direct invitations, show the entry to both the sender and the
recipient. For a private link, show it to the host. An accepted invitation or
joined lobby leads to the game through **Active** or **Finished**.

| State | Start of the 24-hour window |
| --- | --- |
| `Declined` direct invitation | The time the recipient's decline commits. |
| `Cancelled` direct invitation or private link | The time the sender's cancellation commits. |
| `Expired` direct invitation or unused private link | The original invitation deadline, even if expiry is detected later. |

During the window, a participant opening a closed direct invitation sees its
final state. An unused private link shows **Expired** or **Cancelled** and no
join action. An attempt to accept or join an expired invitation returns
`410 InvitationExpired` while the record is still available.

At 24 hours, remove the entry from **Closed invitations**. Lookups and actions
for that invitation return `404 NotFound` from that boundary. The direct
invitation page reports that the invitation is unavailable. The private link
page reports that the link is unavailable and offers guidance to ask the host
for a new one. The server can then remove the unused invitation record.

## Used private lobby links

Keep the association between a used lobby link and its game for as long as the
game is available. Resolve the link to the same game after the original
deadline, including when the game has finished.

| Visitor | Behavior when opening the used link |
| --- | --- |
| Host signed in to the hosting account | Open the existing game as White. |
| Joiner signed in to the account that took Black | Open the existing game as Black. |
| Guest with a valid session for the guest that took Black | Open the existing game as that guest, including access to replay after the game finishes. |
| Other visitor, or a guest without the original valid session | Show that the link is unavailable. The lookup returns `404 NotFound` without a game ID. |

The link resolves the destination. The existing account and guest session
checks authorize access to the game and its replay. The link does not create a
replacement guest session or grant access to a seat by itself. See the
[guest session contract](../games.md#guest-sessions).

## Request replay and quotas

| Operation | Recovery rule |
| --- | --- |
| Create a direct invitation or private lobby | Retry with the original `requestId` and creation parameters for ten minutes from the first successful creation. Return the same object and its current state, with its original deadline. |
| Retry a creation at or after ten minutes | Return `409 InvitationCreationExpired`. The client asks the player to initiate a new invitation with a fresh request ID. The server must reject an old retry even after the original record is removed. |
| Retry a successful direct invitation acceptance | The original recipient recovers the same `gameId` while the game is available and the recipient has access. |
| Retry a successful lobby join | The original account or guest joiner recovers the same `gameId` while the game is available and that seat is authorized. |

Creation retries leave the open-invitation quota and per-opponent rate limit
untouched. The limit of three open outgoing invitations is shared between
direct invitations and private links. A successful direct creation counts
toward the limit of five invitations per ordered pair in five minutes, even
if the invitation closes during that period. A new acceptance or join still
uses the original deadline and the existing participant and concurrency checks.
See the [game HTTP contract](../games.md#http-contract) and the
[lobby API](../games.md#lobby-api).

## Verification examples

| Scenario | Expected result |
| --- | --- |
| An unused private link is created at 12:00. | At 12:05, it becomes expired and a join returns `410 InvitationExpired`. At 12:05 the next day, it is absent from the host's **Closed invitations** and the old URL reports that the link is unavailable. |
| The recipient declines a direct invitation at 12:02. | Both parties see **Declined** in **Closed invitations** until 12:02 the next day. From that time, opening the old invitation returns `404 NotFound`. |
| A create succeeds at 12:00, but the client loses the response. | A retry at 12:09:59 returns the same invitation. At 12:10, the same request returns `409 InvitationCreationExpired` and consumes no quota. This remains true after 24-hour cleanup. |
| A used lobby link is opened after the game finishes. | The host and joiner can open the original game and replay. For a guest joiner, that requires the valid original guest session. A forwarded link does not reveal the game to another visitor. |
