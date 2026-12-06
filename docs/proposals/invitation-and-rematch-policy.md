# Invitation and rematch policy

**Status — Discussion**

A rematch is an invitation to play the same opponent again using settings
from the previous game. Today the offer belongs to the finished game and can
be accepted within five minutes of its result. Acceptance creates a separate
linked game from the standard starting position with the same time control,
reversed colors, and fresh clocks for timed games.
See [rematches in the web app](../games.md#play-from-the-web-app).

Treat direct invitations and rematches as related player actions when
defining eligibility and privacy. The implementation already records rematches
as a distinct game origin.

## Privacy

Incoming invitation preferences and player blocking are open ideas. A
proposed rule is for a player block to prevent both direct invitations and
rematch offers from that player. Decide whether disabling incoming direct
invitations also disables rematches, or whether players can allow rematches
separately. Define what happens to an outstanding offer if a preference changes.

## Rated games

Decide whether rated play allows direct challenges or is limited to matchmaking.
For rematches after a rated game, decide whether to offer a rematch and whether
the new game counts for rating. An unrated rematch is one option. Inheriting
the previous time control is independent of rating eligibility.

See the [Quick Play proposal](quick-play-match-confirmation.md#decisions-before-implementation)
for the open question of starting a rematch while a player is reserved.
