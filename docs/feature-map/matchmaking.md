# Matchmaking

| Capability | Backend | Web |
| --- | --- | --- |
| Find an opponent | One unrated 5+0 queue reserves the two longest-waiting eligible tickets and assigns colors at random. | **Find game · 5+0** starts the search in **My games**, where the player can also cancel it. |
| Keep a search alive | An unmatched ticket expires after 45 seconds without a heartbeat. The API can recover the caller's ticket and the offer that won a race with cancellation. | The page renews the ticket while searching. |
| Start the match | The offer reserves both players for 20 seconds. The second acceptance starts the game and White's clock. | Offer confirmation and recovery in **My games** are tracked in [#95](https://github.com/ChessRealms/Platform/issues/95). |

See [Quick Play match confirmation](../proposals/quick-play-match-confirmation.md)
for the offer and acceptance rules, and [Guest access and casual queues](../proposals/guest-access.md)
for guest eligibility and opponent preferences.

**Measurement.** Joins, heartbeats, cancellations and offer responses share a PostgreSQL lock.
Measure wait time under concurrent searches before changing the locking scheme
or adding pools. See the [Quick Play contract](../games.md#quick-play).
