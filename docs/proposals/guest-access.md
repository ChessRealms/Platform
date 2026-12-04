# Guest access and casual queues

**Status — Discussion**

[Guest play today](../feature-map/guest-play.md) lets a visitor join a friend's
private game without creating an account. The guest can keep playing and reviewing
from the same browser while its session remains valid.

## Guest identity and deadlines

- Keep the guest label independent of the chosen display name. If entering a
  name becomes optional, show a generic name when the visitor leaves it blank.
- Consider a fixed end to the session and an earlier cutoff for starting new
  games or rematches. Explain the cutoff in the UI and keep finished games
  and any future session summary readable until sign-out or final expiry.
- Choose both durations and decide how to settle an active game at final
  expiry, including an untimed game.

## Sign-out and game history

The web app could use the existing revocation endpoint to end the guest's
access to their seats. The other player retains their result, replay and PGN.
Decide when to delete the guest session row and whether to keep or anonymize
the name stored with each game. These decisions affect different records.

## Casual matchmaking

Allow guest search in unrated queues. An account player could turn on
**Exclude guest players**, off by default. Pairing must enforce that setting
on the server. Guests have no equivalent setting and remain ineligible for
ranked queues.
