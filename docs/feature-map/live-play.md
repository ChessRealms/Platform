# Live play

| Capability | Backend | Web |
| --- | --- | --- |
| Make a move | Validates the move against the position and expected revision. Commits the position, revision and move timing together. | The board shows legal destinations, supports keyboard input, prompts for a promotion piece and highlights the last move. |
| Follow the clock and recover the board | The server checks deadlines after locking the game. HTTP returns the current board. SignalR announces changes. | Players see whose turn it is and the remaining time in 5+0. Reconnecting reloads the saved state. |
| Finish a game | Records the result and reason for chess endings, resignation, timeout and draws. Supports draw offers and claims on the current position or an intended move. | Players can resign, offer, accept, decline or claim a draw and see the outcome. |
| Read the move list | The live board returns coordinate moves. The finished-game replay supplies engine SAN, move number and color. | The live list displays coordinates in pairs starting with White. Replay displays SAN (standard algebraic notation). |

## Preserve move selection during draw-offer updates

Offering or declining a draw keeps a selected piece and any open promotion
choices when the position, side to move and legal moves are unchanged. This
also applies to a snapshot received after reconnect. The board clears the
selection when any of those change, the game ends, or the player switches
games or accounts.

## Show SAN in the live move list

**Backlog candidate.** Expose engine notation, move number and mover color on
the live board alongside the existing coordinates. Live play and replay should
agree for castling and promotion and for a fixture starting on Black's turn at
a move number other than one. Move submission and last-move highlighting must
continue to use the coordinate moves. Compare the [live board response](../../src/ChessRealms.Platform.Api/Controllers/GameBoardResponse.cs)
with the [replay response](../../src/ChessRealms.Platform.Api/Controllers/GameReplayResponse.cs).

## Questions for review

During the mobile UI review, check whether the player can locate the clocks,
side to move, last move and promotion choices. A time control with increment
such as 3+2 is a future option. Before rated play, revisit the documented
mating-material limitation for forced lines and blocked positions.
See [game clocks](../games.md#game-clocks) and [game rules](../games.md#http-contract).
