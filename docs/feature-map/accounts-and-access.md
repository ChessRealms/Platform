# Accounts and access

| Capability | Backend | Web |
| --- | --- | --- |
| Register and confirm an email address | Issues a confirmation session, reports delivery state and enforces expiry and resend deadlines. | Registration, check-email, resend and confirmation pages preserve a validated game, lobby or replay destination through sign-in. The countdown uses server time. |
| Sign in | Authenticates a confirmed account by email and password. An unconfirmed account can resume confirmation. | After sign-in, the player returns to the requested game, lobby or replay when a destination was supplied. |
| Recover an account | Sends a password reset link. A successful reset revokes existing refresh sessions. | Forgot-password and reset-password pages let the player set a new password. |
| Manage login sessions | Rotates refresh tokens and supports listing sessions, revoking one, signing out here, and signing out everywhere. | The home page offers **Sign out** and **Sign out of all sessions**. Listing sessions and revoking another one individually are API-only. |
| [Play as a guest](guest-play.md) | A guest cookie identifies the player. Seat access requires a matching participant type and ID. The API can also end the guest session. | A guest can join a private link under a display name and reopen their board, rematch or replay in the same browser profile. There is no guest sign-out control. |

The check-email page holds its confirmation session in memory. After a reload,
it offers sign-in to recover the confirmation flow. Converting a guest seat and
its history to an account remains an open ownership decision.

## List and revoke individual login sessions

**Backlog candidate.** A signed-in player can list their sessions, identify the
current one, and revoke a chosen other session. With two browser sessions, the
revoked one must fail its next refresh while the current one can still refresh.
An already-issued access token keeps its existing lifetime. The API already
returns creation time, expiry and a current-session flag.

See [registration](../registration.md), [sign-in](../login.md), [password reset](../password-reset.md),
[session management](../refresh-tokens.md#session-management) and
[guest sessions](../games.md#guest-sessions).
