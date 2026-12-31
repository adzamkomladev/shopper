# Shopper v2

Supermarket POS for Ghana: a native desktop client, a NativeAOT box and separately hosted web, API, worker and SignalR services. The older TypeScript app is one folder up and shares no code with this one.

## Where things go

Use lowercase flower names under `src/apps` and responsibility names under `src/lib`. Mirror each project under
`tests/apps` or `tests/lib`. Keep shared test drivers in `tests/support`. Document each project in its own README.
Use FusionCache if an application needs a cache.

| Project | Holds | May reference |
| --- | --- | --- |
| `Shopper.Lib.Domain` | Money, tax, quoting, sale events, receipts, postings, audit hashing. No I/O. | nothing |
| `Shopper.Lib.Contracts` | What travels between till and server | Domain |
| `Shopper.Lib.Persistence` | PostgreSQL, migrations, the command pipeline, the audit chain | Domain |
| `Shopper.Lib.Application` | Commands and queries: sales, prices, registers, sign-in | Contracts, Persistence |
| `Shopper.Lib.Jobs` | Runwick jobs and workflows | Application |
| `Shopper.Lib.Server` | ASP.NET Core endpoints and shared host setup | Jobs |
| `Shopper.Apps.Aster` | Customer marketplace and shopping with Inertia.Net SSR and SPA navigation. | Server |
| `Shopper.Apps.Iris` | Merchant signup, subscriptions, licences, archive exports and back office in an Inertia.Net SPA. | Server |
| `Shopper.Apps.Dahlia` | Platform administration in an Inertia.Net SPA. | Server |
| `Shopper.Apps.Rose` | Self-hosted NativeAOT API with embedded Runwick and SignalR. | Server |
| `Shopper.Apps.Poppy` | Hosted JIT API for online shops and their tills. | Server |
| `Shopper.Apps.Lotus` | Hosted Runwick worker and workflow recovery service. | Server |
| `Shopper.Apps.Violet` | Hosted SignalR service for Lily and Iris. | Server |
| `Shopper.Lib.Sync` | The till's HTTP and live client | Contracts |
| `Shopper.Apps.Lily` | The native till (CushtyUI) and its encrypted store | Domain, Sync |

## Rules

- 200 lines at most per `.cs`, `.ts` and `.tsx` file. SQL migrations are exempt.
- Money is `long`, 10,000 to the cedi. Quantities are thousandths, rates basis points. Never a float. Use `Money`.
- Ids are UUIDv7. Every table has `org_id`, taken from the verified session and never from a request.
- Every change runs in `CommandRunner`: one transaction with its audit row and the jobs it announces.
- Every money event posts one balanced entry through `Journal`. Tax comes from the dated rule and is copied onto the line.
- Permissions are data (`role_permission`). Never compare a role name.
- A wait on time or people is a Runwick workflow. Its instance id is the business key.
- JSON is source-generated and SQL parameterised (`Sql`). No reflection, no runtime code generation.
- Migrations are SQL, forward-only, and never edited once applied.
- React: no `useEffect`. Validate with Valibot. Never confirm a sale from a local guess.
- Every action has a key, every target is 44 px, and nothing is said by colour alone.
- Write the test first, then break the rule once to see it fail.

## Commands

```bash
docker compose -f compose.dev.yaml up -d --wait    # PostgreSQL for development
docker compose -f compose.test.yaml up -d --wait   # throwaway PostgreSQL for tests
dotnet run --project tests                         # tests
dotnet csharpier check .                           # C# format
```
