# Invitations and private lobbies

| Capability | Backend | Web |
| --- | --- | --- |
| Invite a specific account | Resolves a confirmed opponent by username or accepts their ID. Creates a pending game with the sender as White and the recipient as Black. | Enter the exact username in **My games**. The recipient can accept or decline, and the sender can cancel. |
| Share a private seat | Creates a lobby. The first eligible account or guest to join takes Black. Joining and creating the active game commit together. | Create and copy a link, preview it, then sign in or choose **Play as guest**. The host's open lobby follows the join to the board. |
| Choose a format | Both invitation paths support untimed play and 5+0. White's clock starts on activation in a timed game. | The sender selects the time control when creating the invitation. |
| Handle expiry, quotas and retries | Both paths use a five-minute deadline and share a limit of three open outgoing invitations. Direct invitations also have a per-opponent limit. A repeated creation request with the same request ID recovers the original object. | Both paths show the countdown and closed state. Returning after registration shows the invitation's current state, including **Expired** if its deadline passed. |

## Open decisions

Should players be able to disable incoming direct invitations or block a
specific sender? Should a shared lobby optionally require a password? Each
affects a different way of joining. For competition between a pending match
offer and a private invitation, see [Quick Play match confirmation](../proposals/quick-play-match-confirmation.md#decisions-before-implementation).

See [how to play](../games.md#play-from-the-web-app) and
[the private lobby contract](../games.md#invite-by-link).
