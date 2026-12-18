# Product proposals

Proposals explain the reasoning behind a change. Check the
[feature map](../feature-map/README.md) for what has shipped and the
[engineering review](../engineering-review/README.md) for evidence about the
current implementation.

- **Discussion** means the behavior is still being decided.
- **Accepted** means the design was agreed and implementation may be pending.
  Link any implementation issues from the proposal.

Keep a proposal's decision status in its own document. Follow the
[documentation guide](../README.md#where-to-record-a-change) when a change ships.

| Proposal | Question |
| --- | --- |
| [Identity email delivery](identity-email-delivery.md) | How can confirmation and password reset progress independently and recover interrupted sends across replicas? |
| [Adaptive email consumers](adaptive-email-consumers.md) | When would it help to vary consumer counts as a queue grows or drains? |
| [Quick Play match confirmation](quick-play-match-confirmation.md) | When do two queued players become participants in an active game? |
| [Quick Play cooldown](quick-play-cooldown.md) | When do repeated declines or missed confirmations temporarily restrict a new search? |
| [Account-wide Quick Play](account-matchmaking.md) | How would a search survive navigation, multiple clients and API restarts, and who pairs eligible players? |
| [Invitation and rematch policy](invitation-and-rematch-policy.md) | How should privacy and future rated play affect invitations and rematches? |
| [Retention for invitations and private lobby links](invitation-retention.md) | How long can players reopen an invitation, recover a game from a used link, or retry a creation request? |
| [Guest access and casual queues](guest-access.md) | How long can guests play or review games, and who can be matched with them? |
| [Incremental live game updates](incremental-live-game-updates.md) | How do live clients apply newly committed moves and recover a full board? |
| [Active game state and move durability](live-game-state.md) | Where should live commands run, when can a move be acknowledged and when would multiple instances help? |
