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
    searching["Searching"] -->|Opponent found| offered["Game found"]
    offered -->|One accepts| waiting["Waiting for opponent"]
    offered -->|Decline or deadline| closed["Offer closed"]
    waiting -->|Decline or deadline| closed
    waiting -->|Both accept before deadline| active["One active game"]
```

Both players see **Game found**, the remaining time, **Accept** and **Decline**.
Reloading recovers the offer and any recorded response. The server checks
the deadline when deciding the result. The second acceptance commits one
game and starts White's clock. A decline or expiry creates zero games.
Concurrent responses have one final outcome, and a retry after creation
recovers the same game.

## Decisions before implementation

| Decision | What the design must specify |
| --- | --- |
| Deadline and notification | How long players have to respond, and how an offer is shown when the search tab loses focus or reconnects. |
| Other ways to start a game | Whether a player can accept a direct invitation or join a private lobby with an open offer. If both actions can race, define which outcome wins. |
| Decline and timeout | Whether an available opponent returns to the queue, whose priority is preserved, and how to avoid immediately repeating the same failed pairing. |
| Repeated declines or missed offers | Which outcomes should be recorded for a later cooldown policy. Decide any penalty separately. |

The design task ends with agreed answers above, a two-player walkthrough of
the screens and a test plan for deadline races, retries and reconnects. Use
those decisions to scope the implementation issue.

## Later pools

Ranked queues, [guest eligibility](guest-access.md#casual-matchmaking),
other time controls and color preferences can be considered later. Keep
the one-search-or-offer rule across pools and document the eligibility and
pairing rules for each pool.
