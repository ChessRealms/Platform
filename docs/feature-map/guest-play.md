# Play as a guest

A friend sends you a private chess invitation. Guest play lets you take the
open seat and play together without creating an account or confirming an email.
Your browser remembers your seat so you can return if the tab closes.

## What can I do today?

1. Open the private link, enter a display name and choose **Play as guest**.
   The server generates your guest ID. A **Guest** badge appears beside your
   display name on the board, in the host's **My games** list, and in the lobby
   when you return before joining. If you share a display name with a
   registered player, only your name gets the badge.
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

See [Guest access and casual queues](../proposals/guest-access.md) for the
proposed session deadlines, sign-out behavior and guest eligibility for queues.
