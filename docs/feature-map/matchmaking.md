# Matchmaking

| Capability | Backend | Web |
| --- | --- | --- |
| Find an opponent | One unrated 5+0 queue reserves the two longest-waiting eligible tickets and assigns colors at random. | **Find game · 5+0** starts the search in **My games**, where the player can also cancel it. |
| Keep a search alive | An unmatched ticket expires after 45 seconds without a heartbeat. The API can recover the caller's ticket and the offer that won a race with cancellation. | Only **My games** renews the ticket. The signed-in app keeps watching the current search across navigation and refreshes on focus, reconnect, or an update from another tab. |
| Cooldown after repeated declines or misses | Three qualifying outcomes in ten minutes restrict new searches for 60 seconds. Retained tickets can still be recovered. | **My games** restores the countdown after reload and enables **Find game** when the deadline passes. |
| Start the match | The offer reserves both players for 20 seconds. The second acceptance starts the game and White's clock. | Accept or decline the offer from the Quick Play panel, including while viewing a direct invitation. Reloading recovers a recorded response. After both confirm, the players can reach the same board. |
| Accept a direct invitation | A successful acceptance ends either participant's search. A ready-check reservation takes precedence over invitation acceptance. | **Accept game** opens the invitation game. If the recipient's ready check won the race, **My games** shows that offer with its original deadline. A searching sender can open the new game from **Active**. |

See [Quick Play match confirmation](../proposals/quick-play-match-confirmation.md)
for the offer and acceptance rules, and [Guest access and casual queues](../proposals/guest-access.md)
for guest eligibility and opponent preferences.

The server records [cooldown outcomes](../games.md#cooldown-outcomes) and
keeps them for ten minutes. The [accepted Quick Play cooldown policy](../proposals/quick-play-cooldown.md)
defines how the admission check uses them.

See the [Quick Play contract](../games.md#quick-play) for current timing and
recovery. The engineering review tracks [offer responses](../engineering-review/findings.md#answering-a-match-offer)
and [queue contention](../engineering-review/investigations.md#queue-contention).
[Account-wide Quick Play](../proposals/account-matchmaking.md) describes the proposed
replacement for page-based renewal.
