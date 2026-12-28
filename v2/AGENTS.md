# Shopper v2

Supermarket POS for Ghana: a native till that sells offline, and one box process that serves the browser, the API, jobs
and live updates. NativeAOT everywhere. The older TypeScript app is one folder up and shares no code with this one.

## Where things go

| Project | Holds | May reference |
| --- | --- | --- |
| `Shopper.Domain` | Money, tax, quoting, sale events, receipts, postings, audit hashing. No I/O. | nothing |
| `Shopper.Contracts` | What travels between till and server | Domain |
| `Shopper.Persistence` | PostgreSQL, migrations, the command pipeline, the audit chain | Domain |
| `Shopper.Application` | Commands and queries: sales, prices, registers, sign-in | Contracts, Persistence |
| `Shopper.Jobs` | Runwick jobs and workflows | Application |
| `Shopper.Api` | The one box process: HTTP, pages, live hub, worker | Application, Jobs |
| `Shopper.Web` | React pages (Inertia) | the pages' props |
| `Shopper.Sync` | The till's HTTP and live client | Contracts |
| `Shopper.Desktop` | The native till (CushtyUI) and its encrypted store | Domain, Sync |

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
dotnet run --project tests/Shopper.Tests           # tests
dotnet csharpier check .                           # C# format
```
