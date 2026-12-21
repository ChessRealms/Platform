# Platform architecture decisions

## Boundaries

The platform remains a modular monolith. Domain has no project dependencies;
Application references Domain, Infrastructure references Application, and Api
composes the application and infrastructure. PostgreSQL and EF Core provide persistence.

Identity is an isolated module under `Infrastructure/Identity`, not a microservice.
It owns `PlatformUser`, its EF stores, DI registration, and migrations. Its separate
`IdentityDbContext` uses the same database as `PlatformDbContext`, but owns the
`identity` schema and its own migration history. MigrationWorker applies platform
migrations followed by Identity migrations; Api never migrates on startup.
These are separate migration operations, not one cross-context transaction.

For future designs, see [scaling options](engineering-review/scaling.md).
The review separates API replicas, worker concurrency, matchmaking ownership
and PostgreSQL replication. The current hosting measurements use one database.

ASP.NET Core Identity types stay in Infrastructure. Application use cases access
Identity through narrow contracts and stable user IDs. The game model stores those
IDs for White and Black.

## Accounts and authentication

Accounts use GUID identifiers and ASP.NET Core Identity for password hashing,
validation, and persistence. Email must be unique (including a database constraint
on normalized email). Confirmed email is configured as a prerequisite for sign-in;
login and refresh enforce it before issuing tokens. Roles are not required yet,
so the context uses the user-only Identity model.

The chosen direction is application-issued JWT access tokens, rotating refresh
tokens, and revocation of individual or all login sessions, without a separate
OAuth authorization server. Access tokens last ten minutes by default; opaque refresh
tokens use JSON transport and PostgreSQL sessions with an absolute 30-day expiration.
Rotation is transactional; reuse revokes the whole session without a grace period.
Existing access JWTs remain valid until expiration plus clock skew.
Google login is optional and can be added later.

Registration, email confirmation, and password recovery expose HTTP endpoints backed
by application contracts and the isolated Identity implementation. Opaque confirmation
sessions and durable email requests live in PostgreSQL. Independent API-hosted
consumers send confirmation and reset messages through the configured SMTP
adapter. Mailpit provides SMTP for local development. See
[registration and confirmation](registration.md) for contracts, limits, and deployment
requirements. Login uses email/password, Identity lockout, and RS256 JWT access tokens.
The API validates JWT signatures, issuer, audience, type, algorithm, and lifetime.
Application endpoints use the `/api` prefix; operational health and OpenAPI
endpoints retain their conventional paths.
See [login and JWT authentication](login.md) for key configuration and scope.
See [refresh tokens and sessions](refresh-tokens.md) for storage, concurrency, and cleanup.
Session management endpoints are available. Angular supports registration, email
confirmation, sign-in, session restoration, sign-out, and password recovery.
Password reset changes the security stamp and revokes login sessions in the same
transaction. See [password recovery](password-reset.md) for delivery and configuration.

## Identity code navigation and errors

Public contracts and types each have their own file. Private test doubles stay with
the tests that use them. Infrastructure is grouped by responsibility:

| Location under `Infrastructure/Identity` | Responsibility |
| --- | --- |
| Root services | Registration and login orchestration, Identity registration |
| `IdentityLoginServiceCollectionExtensions.cs` | API-only login, JWT, and session service registration |
| `IdentityEmailWorker.cs` | One [dispatch loop](registration.md#email-dispatch) per registered dispatcher, with a fresh scope and deadline per attempt |
| `IdentityEmailCleanupWorker.cs`, `IdentityEmailCleanup.cs` | [Scheduled cleanup](registration.md#email-cleanup) of expired confirmation sessions and completed deliveries |
| `EmailConfirmation/` | Confirmation sessions and dispatch, SMTP transport |
| `PasswordReset/` | Reset token provider, password recovery, and reset email dispatch |
| `Sessions/` | Refresh rotation, session configuration and cleanup |
| `Jwt/` | Signing keys, JWT settings and issuance |
| `Tokens/OpaqueToken.cs` | Shared random token generation and hashing; each purpose has its own store |
| `Persistence/` | Entities, context and migrations with stable entity namespaces |

Expected failures (invalid credentials/tokens, duplicate registration, throttling)
return explicit application results. The controller maps known results to HTTP
statuses; an unknown result is a programming error and becomes generic 500 Problem
Details. Unexpected database or Identity update failures also propagate to the API's
exception handler instead of being misreported as invalid credentials or tokens.

Background workers log exception types and typed email failure categories.
Both queues commit a [delivery lease](registration.md#email-dispatch)
before SMTP. After cancellation, the owner can still record the result
within the finalization deadline. If the lease expires first, another
worker can close the attempt and check the remaining recovery budget.
The unconfigured adapter reports `ProviderNotConfigured`.

## Game functionality

The [games API](games.md) supports private games between two confirmed
accounts or between a confirmed account and a guest. Domain owns participation
and the game lifecycle. Application checks
commands and Infrastructure applies chess rules through the ChessRealms.Engine
adapter. PostgreSQL stores a versioned game record and commits each position,
result, and revision together.

The first product milestone is a complete private game between two registered
players. The creator invites a player by username and the recipient accepts
from My games. The browser suite verifies this flow through the first move with
independent sessions. It also covers opening a direct game link before signing
in and restoring the board after reloading or losing the connection. The backend
enforces participant access, move legality, and revision consistency.
SignalR announces board revisions. On updates and reconnect, the Angular board
requests [missing frames](games.md#realtime-synchronization) over HTTP using
its last revision and ply. A full snapshot initializes the board or restores it
when a batch cannot be applied. Periodic reads cover missed notifications.
Realtime delivery stays in the API layer.

Private links let a confirmed account invite a player without knowing their
username. The lobby and its first join are stored in PostgreSQL, and a
successful join creates the active game in the same transaction. A sender's
open links and username invitations share an outgoing cap.

Private games support untimed play and 5+0. PostgreSQL stores both clock balances
and the deadline for the running turn. The API resolves elapsed turns under the
same row lock used for game commands.

Guest sessions let signed-out visitors join an open private lobby. The Platform
schema stores a hash of the browser credential. A guest keeps the same player
ID for game actions, rematches, and replays. Each game seat stores its player
ID and whether it belongs to an account or a guest. Access checks match both
fields. The guest display name is stored separately for presentation, and a
rematch carries the full seat identity into the opposite color.
The migration backfills both seat types using the existing guest names.

Quick Play uses one unrated 5+0 queue for confirmed accounts. PostgreSQL
serializes queue changes and commits the game with both tickets.

Richer lobbies are follow-ups. Private lobbies
may support incoming invitation opt-out, passwords, and spam protection.
Guest-to-account conversion requirements remain open.

Branch protection and repository rules will be configured manually later.

## ChessRealms library plans

These are candidate projects for the ChessRealms organization. Each could live in
its own repository and publish independently alongside `ChessRealms.Engine`.

| Package | Proposed responsibility |
| --- | --- |
| `ChessRealms.Engine` | Existing rules library. Owns positions, legal moves, game history, and chess outcomes. |
| `ChessRealms.Uci` | Universal Chess Interface (UCI) tooling for exchanging positions, search requests, and move responses with chess engines. Its chess-specific code can reuse `ChessRealms.Engine` for positions and move notation. The scope of client and host support is open. |
| `ChessRealms.Search` (working name, originally `ChessRealms.AI`) | Own move selection, including position evaluation and search under time or depth limits. The search library can depend on `ChessRealms.Engine`. A UCI entry point in that repository can combine it with `ChessRealms.Uci` for external clients. |

UCI is the protocol boundary for running an engine as an external program.
An in-process caller could use the search library directly. This keeps the
search reusable from Platform, a UCI executable, or tests. See the
[UCI specification](https://backscattering.de/chess/uci/) and
[Stockfish](https://github.com/official-stockfish/Stockfish).

### Future Platform integration

If Platform adds a computer opponent, Application can define a move provider
that takes a position with its history and a search budget, then returns a
coordinate move. One adapter could call Stockfish through UCI. Another could
call ChessRealms search directly or through its UCI entry point. Platform can
choose the provider per game if it offers both.

A computer-controlled seat would need an explicit participant model. Platform
would run search outside the save transaction and submit the candidate through
the same legality and revision checks used for a player's move. This lets a
stale result be discarded if the game changes during search.

## Delivery order

The [original delivery sequence](https://github.com/ChessRealms/Platform/blob/ed72b93d0a521ea2720e0445c1e4357e16defaed/docs/architecture.md#delivery-order)
describes the progression from identity and game persistence to a playable
board, realtime recovery and timed games. For current capabilities see the
[feature map](feature-map/README.md). The [product roadmap](product-specification.md#roadmap)
tracks future rules and the [engineering review](engineering-review/README.md)
tracks evidence about the current implementation.
