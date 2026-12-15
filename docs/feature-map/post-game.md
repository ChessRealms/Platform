# Post-game

| Capability | Backend | Web |
| --- | --- | --- |
| Play a rematch | Either player can offer. Acceptance within five minutes of the original result creates a separate linked game with reversed colors, the same time control and fresh clocks for timed games. | Offer or accept from the finished board. Both players, including a guest in their original browser, can follow the rematch. |
| Review a finished game | Returns engine positions and SAN with the recorded result. Complete timelines include move timing and, for timed games, clock balances. | Step through moves or autoplay at 1×, 2× or 4×. **Original timing** is available for complete timelines. |
| Export PGN | Uses engine moves and the Platform result. Participants, including the guest in a guest game, can download a finished game. | Choose **Download PGN** on the replay page. |

## Questions for review

See the [mobile review](../engineering-review/investigations.md#lists-and-mobile-use)
for checks on finding rematch, review and export controls.

Personal statistics and ratings are future product decisions. Before assigning
ratings, define which games count, how a result is applied once, and how to
handle a finished game with zero moves.

See the [invitation and rematch policy proposal](../proposals/invitation-and-rematch-policy.md)
for the open decisions about privacy and rematches after rated games.

See [replay and PGN](../games.md#persistence-and-rules) and
[rematches in the web app](../games.md#play-from-the-web-app).
