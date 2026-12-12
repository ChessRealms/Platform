# Invitations and private lobbies

| Capability | Backend | Web |
| --- | --- | --- |
| Invite a specific account | Resolves a confirmed opponent by username or accepts their ID. Creates a pending game with the sender as White and the recipient as Black. | Enter the exact username in **My games**. The recipient can accept or decline, and the sender can cancel. |
| Share a private seat | Creates a lobby. The first eligible account or guest to join takes Black. Joining and creating the active game commit together. | Create and copy a link, preview it, then sign in or choose **Play as guest**. The host's open lobby follows the join to the board. |
| Choose a format | Both invitation paths support untimed play and 5+0. White's clock starts on activation in a timed game. | The sender selects the time control when creating the invitation. |
| Handle expiry, quotas and retries | Both paths use a five-minute deadline and share a limit of three open outgoing invitations. Direct invitations also have a per-opponent limit. A matching creation retry recovers the original object for ten minutes. | Both paths show the countdown and closed state. An expired creation attempt is cleared, and the player can start another. Returning after registration shows the invitation's current state, including **Expired** if its deadline passed. |

See [invitation creation replay](../games.md#invitation-creation-replay) for the
shipped API contract.
See [closed invitation retention](../games.md#closed-invitation-retention) for
the 24-hour visibility window and cleanup. The
[accepted invitation retention policy](../proposals/invitation-retention.md)
also defines the planned behavior of used links.

## Open decisions

See the [invitation and rematch policy proposal](../proposals/invitation-and-rematch-policy.md)
for incoming invitation preferences and blocking. A password for a shared
lobby is a separate decision. For competition between Quick Play and
invitations, see [Quick Play match confirmation](../proposals/quick-play-match-confirmation.md#leaving-quick-play-for-a-direct-invitation).

See [how to play](../games.md#play-from-the-web-app) and
[the private lobby contract](../games.md#invite-by-link).
