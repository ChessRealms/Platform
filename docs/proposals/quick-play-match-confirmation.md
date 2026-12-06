# Quick Play match confirmation

**Status — Discussion**

[Quick Play today](../feature-map/matchmaking.md) pairs two confirmed accounts
in an unrated 5+0 queue and starts White's clock immediately. An offer would
give both players a chance to confirm they are at the board before either
starts spending time.

## First version

Keep the existing unrated 5+0 queue and pairing rule. A match offer reserves
two players with a server deadline and records each player's response. Each
account has at most one active search or offer, including across tabs.

```mermaid
flowchart TD
    searching["Searching"] -->|Cancel search| cancelled["Search cancelled"]
    searching -->|Server reserves both players| offered["Game found"]
    offered -->|Late Cancel search returns this offer| offered
    offered -->|One accepts| waiting["Waiting for opponent"]
    offered -->|Explicit decline| declined["Offer declined"]
    waiting -->|Explicit decline| declined
    declined -->|Declining player| exited["Left Quick Play"]
    declined -->|Other player keeps queue priority| searching
    offered -->|Deadline| expired["Offer expired"]
    waiting -->|Deadline| expired
    waiting -->|Both accept before deadline| active["One active game"]
```

Both players see **Game found**, the remaining time, **Accept game** and
**Decline and leave**.
Reloading recovers the offer and any recorded response. The server checks
the deadline when deciding the result. The second acceptance commits one
game and starts White's clock. A decline or expiry creates zero games.
Concurrent responses have one final outcome, and a retry after creation
recovers the same game.

## What happens if a match is found as I cancel?

Players can spend any amount of time in an active search and cancel freely.
The boundary is the server committing the offer that reserves both players.
The browser may still be showing **Searching** when that happens.

| Server state when it handles **Cancel search** | What the player sees |
| --- | --- |
| The ticket is still searching | The server cancels the ticket. Show **Search cancelled** after confirmation. The player can search again immediately. |
| The offer already exists and this player still owes a response | Keep the offer pending. Show **Game found while you were cancelling. Accept to play or decline to leave Quick Play.** Display the time remaining until the original server deadline. |
| The player already accepted in another tab, or the offer has ended | Show the saved response or final outcome. Open the board if the game started. |

The ready check identifies the format (unrated 5+0) and explains that White's
clock starts after both players accept. **Decline and leave** closes the offer and
leaves this player out of the queue. Only an explicit decline for that offer
records a declined match. An unanswered offer at the deadline records a timeout.

Verify both orderings of cancellation and reservation, including a delayed
offer notification. Bind each command to the search or offer the player saw.
After a retry or reconnect, render the current server state so an old click
cannot answer an offer or cancel a later search.

## Leaving Quick Play for a direct invitation

A player with an active search must choose **Cancel search** and wait for the
server to confirm before accepting a direct invitation.

During a ready check, both players are reserved for the offer and unavailable
for pairing. A player who has yet to answer can choose **Decline and leave**,
then start another search explicitly.
Direct invitations remain visible and keep their original deadline.

## Return to search after an opponent declines

When one player explicitly declines, the server closes the offer and returns
the other player to search immediately with their original queue priority.
This also applies if the other player had yet to answer. The declining player
leaves Quick Play.

Show **Opponent declined · Returning to search** and close the offer dialog
after about two seconds. If a new offer arrives during that interval, show it
and dismiss only the prior message. The delay is for feedback. Pairing can
continue as soon as the server restores the search.

Decide separately how expiry or a lost connection affects queue return,
how to resolve simultaneous declines, and whether the same pair can be
offered another match immediately.

## Decisions before implementation

| Decision | What the design must specify |
| --- | --- |
| Deadline and notification | How long players have to respond, and how an offer is shown when the search tab loses focus or reconnects. |
| Concurrent invitations | Define how accepting a direct invitation competes with a new search in another tab once the previous search has ended. |
| Other ways to start a game | Decide whether the same restriction applies to both players in a direct invitation, to a private lobby join, and to [rematch acceptance](invitation-and-rematch-policy.md). |
| Decline and timeout | Define the outcome for each player when an offer expires. Specify how simultaneous declines are resolved and how disconnects affect queue return. |
| Repeated declines or missed offers | Which outcomes should be recorded for a later cooldown policy. Decide any penalty separately. |

The design task ends with agreed answers above, a two-player walkthrough of
the screens and a test plan for deadline races, retries and reconnects. Use
those decisions to scope the implementation issue.

## Later pools

Ranked queues, [guest eligibility](guest-access.md#casual-matchmaking),
other time controls and color preferences can be considered later. Keep
the one-search-or-offer rule across pools and document the eligibility and
pairing rules for each pool.
