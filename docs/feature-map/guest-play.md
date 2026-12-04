# Play as a guest

A friend sends you a private chess invitation. Guest play lets you take the
open seat and play together without creating an account or confirming an email.
Your browser remembers your seat so you can return if the tab closes.

## What can I do today?

1. Open the private link, enter a display name and choose **Play as guest**.
   The server generates your guest ID. The web app currently displays your
   name followed by the text `(guest)` on the board and in the host's
   **My games** list. The lobby uses the same text when you return as a guest.
2. Play the host's game (untimed or 5+0). You can follow the result, offer or
   accept a rematch, review a finished game and download its PGN.
3. To return, reopen the link or board in the same browser profile. Guest
   access is tied to its cookie. Creating invitations, browsing **My games**
   and searching in **Quick Play** currently require a confirmed account.

The display name is required for a new guest session. A returning guest uses
the same name. Guest profiles have no avatar, customization screen or personal
statistics.

## When does access end today?

- **Invitation.** The link is open for five minutes. Once you have joined,
  its deadline has no effect on your seat.
- **Guest session.** A new session lasts 30 days. Activity can renew it for
  another 30 days, at most once per day. An active guest can therefore keep
  access beyond 30 days from creation. The same expiry covers play and review.
- **Sign-out.** The API can revoke the guest session and clear the cookie. The
  web app has no guest sign-out button. Revocation clears the stored session
  hash. The guest row and game records remain, including the guest name saved
  with each game. The other player keeps access to their game history.

See the [guest session API](../games.md#guest-sessions) and
[guest seat and session tests](../../tests/ChessRealms.Platform.Api.Tests/Games/GameLobbyTests.cs).

## Show guest status as a badge

**Web backlog candidate.** Display the player's name as entered and place a
separate, non-interactive **Guest** badge beside it. Give the badge spacing
and a visible outline or background so it reads as a status label. Keep the
word **Guest** readable on mobile and available to screen readers.

Use the same badge on the board, in **My games**, and beside the returning
guest's name in the lobby. Derive it from the participant's guest status. If
an account and a guest both choose the name **Rook**, only the guest gets
the badge.

## Proposed changes

- **Optional display name.** If entering a name becomes optional, supply a
  generic display name. The guest badge still identifies the participant type.
- **Two deadlines.** Set a fixed session end and an earlier cutoff for play.
  At the cutoff, explain which actions are still available and offer sign-out.
  Keep finished games and any future session summary readable until sign-out
  or final expiry. Choose both durations and specify what happens to a game
  already in progress, including an untimed one.
- **Sign-out and history.** Add a web control that explains that signing out
  gives up access to all seats held by this guest. Preserve the other player's
  result, replay and PGN. Decide separately when to delete the guest row and
  whether to keep or anonymize the display name stored with each game.
- **Casual matchmaking.** Let a guest enter an unrated queue without a lobby
  invitation. A registered player could select **Exclude guest players**, off
  by default. The server would match that player only with other accounts.
  Guests would have no such setting and could only enter casual queues.
  See the [matchmaking map](matchmaking.md).
