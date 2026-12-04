# Platform feature map

Use this map to find a player capability, check how much of it the API and the
web app support, and see where a product decision is still open.

| Domain | Player's goal |
| --- | --- |
| [Accounts and access](accounts-and-access.md) | Create or recover an account, manage a login, or [play as a guest](guest-play.md). |
| [Invitations and private lobbies](invitations-and-lobbies.md) | Invite a specific player or share a seat by link. |
| [Matchmaking](matchmaking.md) | Find an available opponent through Quick Play. |
| [Live play](live-play.md) | Make a legal move, follow the clock, and finish a game. |
| [My games](my-games.md) | Find an invitation or return to an active or finished game. |
| [Post-game](post-game.md) | Play a rematch, review the moves, or export a game. |

The capability tables describe behavior on `main`. Each proposed change has
one home in its domain. Update the relevant row when a change ships. GitHub
Project can track the work and its delivery status.

## Candidates for the project backlog

| Candidate | Scope |
| --- | --- |
| [Show guest status as a badge](guest-play.md#show-guest-status-as-a-badge) | Web UI for the board, game list and private lobby |
| [Preserve move selection during draw-offer updates](live-play.md#preserve-move-selection-during-draw-offer-updates) | Web bug fix |
| [Show SAN in the live move list](live-play.md#show-san-in-the-live-move-list) | Live board API and web feature |
| [List and revoke individual login sessions](accounts-and-access.md#list-and-revoke-individual-login-sessions) | Web feature over an existing API |
| [Ask both players to accept a Quick Play match](matchmaking.md#ask-both-players-to-accept-a-quick-play-match) | Matchmaking feature with open product decisions |
