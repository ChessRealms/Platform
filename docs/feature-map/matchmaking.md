# Matchmaking

| Capability | Backend | Web |
| --- | --- | --- |
| Find an opponent | One unrated 5+0 queue pairs a confirmed account with the longest-waiting available opponent and assigns colors at random. | **Find game · 5+0** starts the search in **My games**, where the player can also cancel it. |
| Keep a search alive | An unmatched ticket expires after 45 seconds without a heartbeat. The API can recover the caller's ticket and the outcome of a match racing with cancellation. | The page renews the ticket while searching. Reopening **My games** resumes a current search or offers **Open last match**. |
| Start the match | Matching commits both tickets and one active game together. White's clock starts immediately. | Both players go straight to the board. |

## Ask both players to accept a Quick Play match

**Backlog candidate.** Keep the first version in the existing unrated 5+0 queue.
A match offer reserves the two players while they decide. The proposed flow is
search → offer with a server deadline → both accept → active game.

| Event | Proposed outcome |
| --- | --- |
| Opponent found | Both players see **Game found**, the remaining time, **Accept** and **Decline**. Each account can have only one live search or offer, including across tabs. |
| First acceptance | The player sees that they are waiting for the opponent. The offer has no active game or running chess clock. Reloading recovers the decision and deadline. |
| Second acceptance before the deadline | Both players open the same game. White's clock starts when the game is created. Retried or concurrent responses create at most one game. |
| Decline or deadline reached before both accept | The offer closes without creating a game. Both players can see the outcome. A late acceptance cannot reopen it. |

Decide before implementation whether players may accept a direct invitation
or join a private lobby while an offer is pending, and whether the waiting
opponent returns to the queue with their original priority after a decline or
timeout. Repeated-decline penalties need their own policy.

Ranked play is a later decision. If more pools are introduced, keep one
active search or offer per account across pools. Decide which time controls a
pool allows (for example, untimed casual games) and whether a requested color
is a preference or a requirement. A computer opponent is a separate future
way to start a game.

The [guest play proposal](guest-play.md#proposed-changes) describes guest
eligibility for casual queues and the account player's opponent preference.

**Measurement.** Joins, heartbeats and cancellations share a PostgreSQL lock.
Measure wait time under concurrent searches before changing the locking scheme
or adding pools. See the [Quick Play contract](../games.md#quick-play).
