# Product proposals

The repository records the current product and decisions about changing it.
Start with the [feature map](../feature-map/README.md) for current behavior.
Use one proposal per topic for ideas that need discussion or have been agreed
but have yet to ship. GitHub Project tracks the issues created to do the work.

- **Discussion** means the behavior is still being decided.
- **Accepted** means the design was agreed and implementation may be pending.
  Link any implementation issues from the proposal.

When a change ships, describe the shipped behavior in the feature map and link
to the relevant implementation or decision. For periodic reviews, start from
`main` and report the commit reviewed. Separate shipped changes and open
decisions, and cite the files or pull requests behind each finding.

| Proposal | Question |
| --- | --- |
| [Quick Play match confirmation](quick-play-match-confirmation.md) | When do two queued players become participants in an active game? |
| [Quick Play cooldown](quick-play-cooldown.md) | When do repeated declines or missed confirmations temporarily restrict a new search? |
| [Invitation and rematch policy](invitation-and-rematch-policy.md) | How should privacy and future rated play affect invitations and rematches? |
| [Retention for invitations and private lobby links](invitation-retention.md) | How long can players reopen an invitation, recover a game from a used link, or retry a creation request? |
| [Guest access and casual queues](guest-access.md) | How long can guests play or review games, and who can be matched with them? |
| [Incremental live game updates](incremental-live-game-updates.md) | How do live clients apply newly committed moves and recover a full board? |
