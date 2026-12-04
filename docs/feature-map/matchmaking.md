# Matchmaking

| Capability | Backend | Web |
| --- | --- | --- |
| Find an opponent | One unrated 5+0 queue pairs a confirmed account with the longest-waiting available opponent and assigns colors at random. | **Find game · 5+0** starts the search in **My games**, where the player can also cancel it. |
| Keep a search alive | An unmatched ticket expires after 45 seconds without a heartbeat. The API can recover the caller's ticket and the outcome of a match racing with cancellation. | The page renews the ticket while searching. Reopening **My games** resumes a current search or offers **Open last match**. |
| Start the match | Matching commits both tickets and one active game together. White's clock starts immediately. | Both players go straight to the board. |

See [Quick Play match confirmation](../proposals/quick-play-match-confirmation.md)
for the proposed offer and acceptance flow, and [Guest access and casual queues](../proposals/guest-access.md)
for guest eligibility and opponent preferences.

**Measurement.** Joins, heartbeats and cancellations share a PostgreSQL lock.
Measure wait time under concurrent searches before changing the locking scheme
or adding pools. See the [Quick Play contract](../games.md#quick-play).
