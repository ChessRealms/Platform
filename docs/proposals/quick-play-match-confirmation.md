# Quick Play match confirmation

**Status — Accepted** ([design issue #91](https://github.com/ChessRealms/Platform/issues/91))

The ready-check flow reserves both players in the unrated 5+0 queue for
20 seconds. Both must confirm before White's clock starts.
The existing pairing order, random color assignment and queue eligibility apply.

The [feature](https://github.com/ChessRealms/Platform/issues/92) has separate
tasks for the [offer lifecycle](https://github.com/ChessRealms/Platform/issues/93),
[invitation acceptance](https://github.com/ChessRealms/Platform/issues/94)
and [web flow](https://github.com/ChessRealms/Platform/issues/95).

## Search and offer transitions

Each player has at most one search, reserved offer or active game. The
server orders competing operations on the affected participants and checks
the deadline after obtaining exclusive access. A response qualifies only
while server time is strictly before the deadline. The server resolves an
overdue offer before processing another action, even if expiry cleanup or
notification is delayed.

| Server state and event | Acting player's view | Other player's outcome |
| --- | --- | --- |
| Searching ticket is cancelled before pairing | Search cancelled. A new search requires an explicit action. | Other tickets remain eligible. |
| Pairing commits first, then a cancel arrives for that ticket | Game found, with the original deadline and the actions still available. | The reservation and remaining time are preserved. |
| Two tickets are reserved | Game found with the format, countdown, **Accept game** and **Decline and leave**. | Same offer and deadline. No game or clock yet. |
| One accepts | **Waiting for opponent** until the offer resolves. Acceptance is final for this offer, including across tabs. | Can still accept or decline. |
| Second player accepts before expiry | Open the board. Both acceptances, the game and clock start are committed consistently. | Open the same board. A retry recovers the same game. |
| An unanswered player explicitly declines before expiry | Leave Quick Play. | Return immediately to search with original queue priority, even if still unanswered. Show **Opponent declined · Returning to search** for about two seconds. A newer offer takes precedence. |
| Deadline with one acceptance | The player who accepted resumes search with original priority. | The unanswered player sees **Offer expired** and leaves search. |
| Deadline with neither acceptance | Offer expired. Start another search explicitly. | Same outcome. Record a missed response for each player. |

A disconnect leaves the recorded response and deadline intact. On returning
to search, start a fresh heartbeat window using the existing 45-second
ticket lifetime and retain the original queue priority. A player who remains
offline then ages out normally. A player who left may explicitly search
again and match the same opponent under the usual pairing rule.

Bind cancellation to the ticket and its last observed offer, if any. A
cancellation from before reservation cannot cancel a restored search. Bind
responses to the offer. For two
near-simultaneous declines, the first closes the offer. Honor the second
player's leave request only while they are still in the search restored
from that offer. If they have already cancelled, searched again or received
another offer, return their current state. An old click can never answer a
new offer. Record explicit declines and missed responses separately from
ordinary cancellations and service failures. Penalties are outside this release.

A failed game-start transaction rolls back the second response and game
creation together. Retry against the authoritative state and original
deadline. If the commit succeeded but the reply was lost, return the game.
If the server observed an on-time second response but failed to commit it,
report the service failure to the caller and exclude that failed attempt
from any missed-response penalty.

## Leaving Quick Play for a direct invitation

Sending, receiving or viewing an invitation leaves both searches alone.
**Accept invitation** is one action. At commit, check the invitation,
deadline, settings and both participants. Activation of the pending game
and closure of any searching tickets for either player succeed together.
Failed acceptance preserves both players' searches and priority. A
reservation keeps the invitation visible until its original deadline.

| Event | What the players see |
| --- | --- |
| Alice invites Bob while Bob searches. | Bob can keep searching or accept. Alice sees her pending invitation. |
| Alice then enters search. Bob accepts while both are still searching. | Both searches end. Alice and Bob open the invitation game. The same rule applies if only Alice or only Bob was searching. |
| Bob clicks accept after the server has reserved him and Carol, before his tab shows the offer. | Bob recovers **Game found** or his recorded acceptance. Carol retains her offer. Alice's invitation retains its deadline. |
| Alice was reserved first, or either player already has an active game. | Bob sees that the invitation cannot start. Each player retains their own current state. Only a participant in the active game can open its board. |
| Search admission and invitation acceptance race across tabs. | If search commits first, a successful acceptance closes it. If acceptance commits first, the later search returns the active-game state. |

## Other ways to start a game

Apply the same participant check to accounts and eligible guest seats.
For a private lobby or rematch, the first version requires both participants
to be idle. Opening a lobby or making a rematch offer does not reserve a
seat against Quick Play. Starting search keeps the link or offer open.
A conflict leaves the original deadline in place.

| At activation | Direct invitation | Private lobby join | Rematch acceptance |
| --- | --- | --- | --- |
| Both idle and otherwise eligible | Activate pending game. | Admit joiner and start with host. | Create linked game for both players. |
| Either or both searching | Activate and close both participants' searching tickets atomically. | Show unavailable. The searching host or joiner must cancel before a join can succeed. | Show unavailable. The searching offerer or recipient must cancel before acceptance can succeed. |
| Either reserved, including after accepting | Preserve offer and block activation. | Preserve offer and block join. | Preserve offer and block acceptance. |
| Either already playing | Block a competing start. | Block a competing start. | Block a competing start. |

If a lobby join or rematch commits before a concurrent search, both players
can open the game and search admission is blocked. A failed attempt neither
consumes the lobby seat nor creates a rematch. Recover a previously committed
success on a supported retry before evaluating a fresh start.

## Two-player walkthrough

1. Alice and Bob search from **My games**. Both see **Game found · Unrated
   5+0** with the same countdown. The screen explains when White's clock starts.
2. Alice accepts. Her other tab also shows **Waiting for opponent**.
   Bob, returning from a hidden tab, recovers the current offer and its
   remaining time. While hidden, a connected tab indicates a pending offer
   in its title. Focus, reload and reconnect refresh authoritative state.
3. If Bob confirms in time, both open the same board. If Bob declines,
   he leaves Quick Play and Alice sees her resumed search. If Bob misses
   the deadline, he sees **Offer expired** and Alice resumes search.
   A delayed notification or dismissal for this offer cannot replace a
   newer offer or close its dialog.

## Verification matrix

| Check | Ordering or input | Expected result |
| --- | --- | --- |
| Cancel versus reservation | Force each commit order and delay the notification. | Cancellation wins and the other ticket stays eligible, or both remain reserved and cancel recovers the offer. |
| Invitation versus reservation | Pair either sender or recipient first, then reverse the order. Repeat with both searching. | Exactly one outcome: the reservation survives or the invitation game starts and both tickets close. A failed or expired invitation preserves queue position. |
| Search admission versus game start | Exercise both seats and both orders for direct invitations, lobby joins and rematches. | Apply the activation table. Neither seat can acquire a second game or search from a stale tab. |
| Confirmation versus expiry | Submit the second response just before, exactly at and after the deadline. Run with delayed expiry cleanup. | Only the first case starts a game. For expiry, assert each participant's queue membership and priority. |
| Concurrent responses | Accept twice, accept against decline, decline twice, and replay commands after a new ticket or offer. | One final offer outcome. No duplicate game or clock start. A second decline can leave only its own restored search. |
| Retry after failure | Roll back game creation, then retry. Separately lose the response after a successful commit. | Recover the pending or expired offer after rollback, or the same active game after commit. |
| Reconnect and missed notifications | Hide or disconnect before and after acceptance, including both players missing the deadline. | Recover remaining time, saved response, resumed search, expiry or board according to server state. A stale event cannot replace the recovered state. |

Guest matchmaking, ranked pools, additional time controls and cooldowns
remain separate product decisions. See [guest eligibility](guest-access.md#casual-matchmaking).
