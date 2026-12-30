# Live play

| Capability | Backend | Web |
| --- | --- | --- |
| Make a move | Validates the move against the position and expected revision. Commits the position, revision and move timing together. | The board shows legal destinations, supports keyboard input, prompts for a promotion piece, highlights the last move and offers [animations and sounds](../games.md#play-from-the-web-app) for both players. |
| Follow the clock and recover the board | The server checks deadlines after locking the game. HTTP returns the current board. SignalR announces changes. | Players see whose turn it is and the remaining time in 5+0. Reconnecting reloads the saved state. |
| Finish a game | Records the result and reason for chess endings, resignation, timeout and draws. Supports draw offers and claims on the current position or an intended move. | Players can resign, offer, accept, decline or claim a draw and see the outcome. |
| Read the move list | The live board and replay return engine SAN, move number and color alongside coordinate moves. | The live list and replay display SAN (standard algebraic notation) with the recorded move numbers and colors. |

## Preserve move selection during draw-offer updates

Offering or declining a draw keeps a selected piece and any open promotion
choices when the position, side to move and legal moves are unchanged. This
also applies to a snapshot received after reconnect. The board clears the
selection when any of those change, the game ends, or the player switches
games or accounts.

## Show SAN in the live move list

Live play and replay share engine notation for moves including castling and
promotion. The move list uses the numbering and side to move from the recorded
starting position. Move submission and last-move highlighting use coordinate
moves.

## Questions for review

See [legal move hints](../engineering-review/findings.md#legal-move-hints),
[automatic draws](../engineering-review/findings.md#automatic-draws),
[mobile checks](../engineering-review/investigations.md#lists-and-mobile-use)
and [move latency](../engineering-review/move-latency.md).

A time control with increment such as 3+2 is a future option.
Before rated play, revisit the documented
mating-material limitation for forced lines and blocked positions.
See [game clocks](../games.md#game-clocks) and [game rules](../games.md#http-contract).
