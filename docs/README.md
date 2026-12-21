# Platform documentation

| I want to… | Start here |
| --- | --- |
| Read the product roadmap, rules, and open decisions | [Product specification](product-specification.md) |
| See which features exist in the API and web app | [Feature map by domain](feature-map/README.md) |
| Find an established problem, its evidence or a previous fix | [Engineering review](engineering-review/README.md) · [Findings](engineering-review/findings.md) |
| Pick a question to test or measure | [Investigations](engineering-review/investigations.md) · [Review coverage](engineering-review/coverage.md) |
| Compare design options and accepted decisions | [Product proposals](proposals/README.md) |
| Invite someone, find a match, or learn the board controls | [Play from the web app](games.md#play-from-the-web-app) · [Quick Play](games.md#quick-play) |
| Play from an invitation without creating an account | [Play as a guest](feature-map/guest-play.md) |
| Run the platform or test email delivery locally | [Start the AppHost](../README.md#run-locally) · [Clean database](../README.md#start-with-a-clean-postgresql-database) · [Mailpit](registration.md#local-mailpit) |
| Work on accounts or sessions | [Registration and confirmation](registration.md) · [Sign-in](login.md) · [Refresh and sign-out](refresh-tokens.md) · [Password recovery](password-reset.md) |
| Integrate a game client | [Game HTTP contract](games.md#http-contract) · [Lobby API](games.md#lobby-api) · [Realtime updates](games.md#realtime-synchronization) |
| Check the architecture or run tests | [Architecture decisions](architecture.md) · [Build and test](../README.md#build-and-test) · [Browser E2E](identity-e2e.md#run-locally) |
| Review dependencies or evaluate an update | [Current versions](dependency-updates.md#inspect-current-versions) · [Review workflow](dependency-updates.md#review-workflow) |

## Where to record a change

| What changed? | Update here | Keep in sync by linking |
| --- | --- | --- |
| Product rule or priority | [Product specification](product-specification.md) | Link the design rationale in [proposals](proposals/README.md). |
| Behavior on `main` | The relevant [feature row](feature-map/README.md) for API and web availability | Put exact request, timing and recovery semantics in the domain contract above. |
| System boundary or runtime dependency | [Architecture](architecture.md) | Link the contract and local setup that use it. |
| Evidence from code, tests or measurements | [Engineering review](engineering-review/README.md) | Keep one entry per observation. Link it from the affected feature. |
| Implementation scheduling and progress | [GitHub issues](https://github.com/ChessRealms/Platform/issues), Project and PRs | Link the issue or change from the finding or proposal. |

When a change ships, check the affected row, contract and regression test
together. Update the specification if the rule changed. Close any related
finding against the merged revision. A design decision alone does not change
what the feature map reports.
