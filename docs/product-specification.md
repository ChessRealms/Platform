# ChessRealms Platform Product Specification

This document records what players can do today, the behavior we want to
deliver, and the decisions still to make. Use the [feature map](feature-map/README.md)
for API and web coverage, the [product proposals](proposals/README.md) for
design details, and GitHub issues for delivery status.

## Roadmap

| Horizon | Work |
| --- | --- |
| Current delivery | [Guest badge #70](https://github.com/ChessRealms/Platform/issues/70), [live move selection #71](https://github.com/ChessRealms/Platform/issues/71), [live SAN #72](https://github.com/ChessRealms/Platform/issues/72), and [session management UI #73](https://github.com/ChessRealms/Platform/issues/73). |
| Next design pass | Define how both players become available for a new game, how an untimed game ends, and how a Quick Play offer recovers from decline, timeout, or reconnect. Start the ready-check design with the existing account-only 5+0 queue. |
| Later exploration | Untimed casual search and more presets, guest queue eligibility, invitation privacy, personal statistics, rated play, and social features. |

**Implemented** identifies behavior on `main`. **Agreed** identifies a
product rule that still needs delivery. **Proposed** identifies a candidate
design. **Open** identifies a decision that still needs an answer.

## Accounts and sessions

- **Implemented.** Registration requires email, a unique username, and a
  password. The standard flow confirms email before sign-in. Registration
  queues delivery and issues a scoped credential for polling and resend.
  Valid credentials for an unconfirmed account resume confirmation without
  creating a login session. Manual and automatic confirmation requests share
  an account-level limit. The browser uses server time for the countdown,
  preserves a validated invitation or game destination, and can resume
  confirmation from sign-in after a reload.
- **Implemented.** A successful sign-in creates a session with a short-lived
  access token and a rotating refresh token. The API can list and revoke
  individual sessions. The web app offers sign-out here and everywhere.
  Revocation prevents further refreshes. An ordinary access token may still
  be accepted until expiry plus clock skew.
- **Implemented.** Password reset sends mail asynchronously and returns a
  generic response for valid requests, including unknown, ineligible, and
  throttled addresses. Delivery status is available for confirmation.
  Successful password reset revokes existing refresh sessions.
- **Open.** Define changing an email address, username, or password while
  signed in, account deletion, and any session actions that need recent
  reauthentication or immediate access-token revocation.

See [accounts and access](feature-map/accounts-and-access.md) for the current
flows, session contracts, and linked tests.

## Guest play

- **Implemented.** A visitor can take the open seat in a private lobby using
  a display name. The server assigns a guest ID and recognizes the seat in
  the same browser through a revocable cookie. The guest can play, take a
  rematch, review the game, and download PGN. The session lasts 30 days with
  renewal at most once per day. Guests have no general **My games** list or
  Quick Play entry. The API supports guest sign-out.
- **Agreed.** Guest play is casual only. The web app should show guest status
  separately from the display name. See [#70](https://github.com/ChessRealms/Platform/issues/70).
- **Proposed.** Give guest sessions a fixed review lifetime and an earlier
  cutoff for starting new games. If guests enter casual queues, offer
  account players an opt-in **Exclude guest players** setting and enforce it
  for both sides during pairing.
- **Open.** Decide how cutoff and expiry affect an active seat, what sign-out
  retains or anonymizes, and how a guest could prove seat ownership when
  moving to an account. A guest ID identifies a session and its seats.

See [guest play today](feature-map/guest-play.md) and
[guest access and casual queues](proposals/guest-access.md).

## Live games

- **Implemented.** Human players can play untimed or 5+0 games. The engine
  validates chess moves and provides positions and notation. Platform owns
  participant authorization, revisions, clocks, draw offers, and the
  recorded result. The server commits the position, revision, and move
  timing together. A reconnect recovers the board over HTTP.
- **Agreed.** A participant can have at most one active game, including an
  untimed game. Apply this rule to both seats and every game origin. Offer
  the existing board when a player already has an active game.
- **Agreed.** Untimed live games need a finite inactivity policy so an
  abandoned game releases both participants. The intended places to play
  untimed are direct invitations, private lobbies, and casual matchmaking.
  Put timing details in the format help and expanded rules. If an expiry
  can affect the result, show the warning on the board.
- **Open.** Set the untimed inactivity and reconnect deadlines, and decide
  whether a separate maximum game duration is needed. Consider server-side
  control of these limits, with the policy fixed for a game when it starts.
  Decide when a game is eligible for a result and what happens if neither
  player returns or claims a result. Establish how existing active games
  will be handled before enabling exclusivity.

### Untimed outcomes under discussion

| Situation | Candidate behavior |
| --- | --- |
| The opponent disconnects | Show the connection state and allow time to return. Track presence across tabs. Keep the board recoverable and distinguish a lost connection from an idle player who remains connected. |
| The opponent's turn deadline passes | Consider **Claim win** for the waiting player once the game qualifies to be scored. A reconnect or a refreshed tab would leave the turn deadline unchanged. An abuse report is a separate action from claiming the game. |
| Readiness or scoring eligibility is unclear | Consider mutual readiness as the threshold. Decide whether the first move also matters and what establishes the host's readiness in a private lobby. |
| Both leave or a game ends without a scored result | Consider **Not scored** with the reason visible in history. Retain recorded moves, exclude the game from played-game totals, win rate, and rating, and skip rematch eligibility. |

See [live play](feature-map/live-play.md) and the
[game contracts](games.md#http-contract).

## Direct invitations

- **Implemented.** A confirmed account can invite another confirmed
  account by ID or exact username for untimed or 5+0 play. Multiple incoming
  invitations can coexist. The recipient can accept or decline, the sender
  can cancel, and the invitation expires after five minutes. The acceptance
  activates the existing pending game. Creation quotas and request replay
  apply.
- **Agreed.** A player must cancel their own search before accepting a
  direct invitation. During a ready check the invitation stays visible and
  keeps its deadline. Starting the invited game requires both seats to
  satisfy the [participation rules](#participation-across-workflows).
- **Open.** Decide who can send invitations, including future friendship,
  guest eligibility, and blocking rules. Define what a privacy change does
  to existing offers and whether rematch preferences are shared.

See [invitations and private lobbies](feature-map/invitations-and-lobbies.md)
and [invitation and rematch policy](proposals/invitation-and-rematch-policy.md).

## Private lobbies

- **Implemented.** A host can share a link for untimed or 5+0 play. The first
  eligible account or guest to join before the deadline takes the open seat
  and starts the game in the same transaction.
- **Agreed.** A lobby must respect an active search or ready-check
  reservation. Once the server has admitted the host to search, joining
  their lobby cannot start a competing game.
- **Open.** Choose whether starting a search closes an existing lobby
  through an explicit action, or leaves the link open with joining
  temporarily blocked. Define what both players see if joining wins before
  search admission. A password, guest exclusion, and a separate
  two-player lobby ready check remain proposals. If settings or membership
  can change after readiness, decide when players must confirm again.

## Matchmaking

- **Implemented.** Quick Play pairs confirmed accounts in one unrated 5+0
  queue, takes the longest-waiting eligible ticket, and assigns colors
  randomly. It starts the game immediately. An unmatched ticket expires
  after 45 seconds without a heartbeat. The client can recover the latest
  ticket or match result.
- **Agreed.** In the ready-check flow each participant can have only one
  search or match offer across pools. Finding a pair reserves both players
  in an offer with a server deadline. Both must accept that offer before
  the server commits the game and starts its clock. A failed offer creates
  no game.
- **Agreed.** **Cancel search** is freely available while searching. If an
  offer was already committed, the server returns it with its existing
  deadline. **Decline and leave** acts on the offer and leaves that player
  out of search. A late search cancellation never counts as a decline.
- **Agreed.** After an explicit decline, return the other player to search
  immediately with their original priority, even if they had yet to answer.
  The offer shows **Opponent declined · Returning to search** and closes
  after about two seconds. If a new offer arrives meanwhile, show it without
  letting the previous message close it.
- **Open.** Set the offer duration and notification behavior when the tab
  is hidden or reconnecting. Define the outcomes for timeouts, simultaneous
  declines, withdrawal after accepting, and failure during game creation.
  Decide how lost connections and immediate repeat pairings affect queue
  return. A possible expiry policy returns a player who already accepted,
  while players who missed the deadline leave the search.
- **Proposed.** Extend casual matching with untimed and additional timed
  presets, guest filters, and soft or strict color preferences. Pairing
  would honor both players' hard constraints before assigning sides. Hidden
  casual MMR, unrestricted search, and escalation for repeated declines or
  missed offers are separate decisions. Keep ordinary search cancellation
  free and distinguish player actions from service failures.

See [current matchmaking](feature-map/matchmaking.md) and the
[Quick Play ready-check proposal](proposals/quick-play-match-confirmation.md).

## Participation across workflows

This matrix describes the intended policy. Today the individual game, lobby,
and queue operations guard their own resources. The four paths do not share
a participant-wide exclusivity check.

| Player state | Accept a direct invitation | Start another search | Join a lobby or accept a rematch |
| --- | --- | --- | --- |
| Idle | Subject to invite and opponent eligibility | Subject to queue eligibility | Subject to workflow and opponent eligibility |
| Searching | Cancel search first | Keep a single search | **Open.** A lobby join cannot start a game against a searching host. Resolve other lobby and rematch cases for both seats. |
| Ready check pending | Wait for the offer to end or explicitly decline if eligible to answer | Recover the existing offer | A conflicting game cannot start while either participant is reserved. Decide how each workflow reports the conflict. |
| Active game | Block acceptance and offer the existing board | **Open.** Define how search admission behaves while a player is already playing. | Block a competing game start and expose the current state. |

- **Agreed.** Revalidate both typed participant identities (account or guest)
  and the selected settings at the commit boundary. A competing start can
  commit at most one active game for a participant. A duplicate operation
  recovers its existing result where the workflow supports replay.
- **Open.** Specify when each workflow reserves and releases both seats,
  including finishing a game at its deadline and racing a new start.
  Decide how invitations sent during search or play should behave. Choose
  concrete database coordination after the compatibility rules are clear.

## History, replay, and rematches

- **Implemented.** **My games** shows invitations, active games, finished
  games, and closed invitations. The account's list uses cursor pagination
  and refreshes from server state when notified. Finished-game replay
  provides engine SAN and recorded timing where available. PGN combines
  engine moves with the Platform result.
- **Implemented.** A rematch creates a separate linked game from the
  standard starting position, with reversed colors, the same time control,
  and fresh clocks. The five-minute window starts when the original game
  finishes. The original game remains in history.
- **Agreed.** Treat a rematch as an invitation to play again when reasoning
  about eligibility and privacy. Its preserved settings and link to the
  original game are part of its own contract.
- **Open.** Decide which endings qualify for statistics or rematches,
  especially zero-move and unscored games. History retention, guest access
  after expiry, filters, and result corrections need their own policies.

See [My games](feature-map/my-games.md) and [post-game](feature-map/post-game.md).

## Rated play and social features

- **Agreed.** Future rated play is limited to accounts and eligible timed
  formats. Guests and untimed games are ineligible. Rated pairing cannot
  guarantee a selected color.
- **Open.** Choose rated presets, rating modes and matchmaking rules.
  Define which games count, how each result is applied once, and how to
  handle direct challenges, rematches, and corrections.
- **Proposed.** Personal statistics, friends, invitation privacy, and live
  spectating. Decide who can see activity or watch a private game and how
  blocking affects pending invitations. Spectator access needs its own
  authorization and fair-play rules.

## Engineering constraints

- **Implemented.** Platform is a modular monolith. PostgreSQL stores game
  and Identity records. Identity owns its schema. The API applies game
  commands, and SignalR announces committed board and list changes. HTTP
  supplies authoritative state after a missed notification or reconnect.
  Durable email delivery runs in the API. A provider can accept a message
  before its delivery state is saved, so duplicate sends are possible.
- **Agreed.** Evaluate deadlines using server time at the serialized decision
  point. Bind commands to the specific game revision, ticket, or offer they
  target. Persist successful outcomes before acknowledging them and test
  concurrent commands across different initiation paths. Apply business
  eligibility and quotas independently of HTTP rate limits.
- **Open.** Measure first-page latency with overdue games and queue lock
  wait under concurrent search traffic. Set performance and recovery
  targets before changing background processing or queue coordination.
  Verify recorded-game compatibility when updating the Engine package.

See [architecture decisions](architecture.md) and
[browser testing](identity-e2e.md).

## Maintaining and reviewing this specification

Update the relevant domain when a product decision changes. Change an item
to **Implemented** when its behavior reaches `main` and update the linked
feature map or contract. Keep implementation scope and work status in
GitHub issues and keep detailed design alternatives in the linked
proposals.

For a repeat review, record the `main` commit and compare each relevant
rule with code, persistence, tests, and repository docs. Cite the evidence
for each discrepancy. Report whether tests were run, and distinguish
missing behavior, an implementation conflict, and an open product decision.
For cross-workflow changes, verify both seats, transaction boundaries,
deadlines, duplicate requests, and recovery after a lost response.
