# ChessRealms web app

Standard Angular CLI application with standalone components, routing, CSS, and Vitest.

From this directory:

```shell
npm ci
npm start
npm run build
npm test -- --watch=false
```

The standalone development server is available at http://localhost:4200.
To run the full platform, start the Aspire AppHost from the repository root;
it installs npm dependencies and starts this application as the `web` resource.
Open the endpoint shown in the Aspire dashboard.

## API connection

Browser requests use same-origin `/api/*` URLs. During development, the
Angular server proxies those requests to the API without changing the path.
AppHost supplies the API endpoint to `web` through its resource reference, so its assigned port is not baked into
the frontend. Run the full platform through AppHost to use this automatically.

For a standalone Angular server, start the API separately and set
`PLATFORM_API_TARGET` to its origin before running `npm start`. For example, if the
API uses the repository's HTTPS launch profile:

```powershell
$env:PLATFORM_API_TARGET = 'https://localhost:7011'
npm start
```

The target must be an HTTP or HTTPS origin, without a path or credentials. A
development certificate can be used by the local proxy. No browser-facing API
port or CORS policy is required. Restart `ng serve` after changing the target.
When publishing the static frontend, its host must route `/api/*` to the API
without changing the path. The development proxy does not run in a production build.

`IdentityApiClient` contains typed request/response contracts for the existing
identity endpoints. Its protected methods take an access token explicitly; the
confirmation status/resend methods take their separate opaque session token.
The client does not store tokens or retry refresh requests. Callers can use
`classifyIdentityApiError` to distinguish a network failure from an HTTP response.

### Live board schema

The live board uses the [shared Protobuf schema](../../docs/proposals/live_game_board_v1.proto).
When editing that schema, regenerate the checked-in TypeScript model with
`npm run generate:live-game-board -- <path-to-protoc>` after `npm ci`.
The backend's restored `Grpc.Tools` package includes the compiler for each
supported platform. The generation command also works with `protoc` on PATH.

## Registration and sign in

The `/register` and `/login` pages open `/check-email` when the API requires
confirmation. That page checks status and offers resend when the server permits it.
The confirmation session is held in memory. Sign in again if you reload the page
or the session expires. A link from the email opens `/confirm-email` in any browser
and can be used independently of the waiting page.

When sign-in begins from a game, lobby, or replay, the destination also follows
the registration and confirmation flow. The original tab keeps the destination
in the URL. The confirmation link can restore it in another tab of the same
browser profile using a short-lived, account-specific hint that contains no
authentication or confirmation token.

AppHost serves Angular over HTTPS in Development. Trust the local development
certificate with `dotnet dev-certs https --trust` and open the HTTPS `web` endpoint
in the Aspire dashboard. Registration auto-confirmation is enabled by default.
Set `Mailpit__Enabled=true` to use [local email delivery](../../docs/registration.md#local-mailpit).

Successful sign-in opens the requested destination or the protected `/home` page. Reloading or reopening
the browser restores the session while its refresh cookie remains valid. The
home page lists login sessions, identifies the current one, and lets the player
revoke another session, sign out here, or sign out everywhere. Tabs can share the
cookie and coordinate refresh when they use the same origin in a browser with
Web Locks support. See [browser session transport](../../docs/refresh-tokens.md#browser-transport).
