# Shopper v2

A supermarket till for Ghana that keeps selling when the network is down. Shopper has two native programs.

- **The box**: one process that serves the back office, the browser checkout, the tills' API, live updates, jobs and
  workflows. PostgreSQL holds the record.
- **The till**: a native window with its own encrypted store. It sells offline and sends each sale once.

The rules for working here are in [AGENTS.md](AGENTS.md). See [Day 1 evidence](docs/day1.md) and
[Day 2 progress and stock-count limitations](docs/day2.md). The [Day 3 guide](docs/day3.md) covers the checkout,
receipts, public site, operator console and Linux package. See [Day 4 management and handover](docs/day4.md)
for staff tasks, stock recovery, billing and shop moves.

For a new standalone shop, follow [first owner setup](docs/day4/local.md) before enrolling registers.

## Develop

Needs the .NET 10 SDK, Bun and Docker.

```bash
docker compose -f compose.dev.yaml up -d --wait
```

```bash
cd src/Shopper.Web && bun install && bun run build
```

```bash
cd src/Shopper.Api && dotnet run -- demo
```

`demo` makes one shop and prints who can sign in. It does nothing to a database that already has a shop. Then start the box
and open http://127.0.0.1:5180:

```bash
cd src/Shopper.Api && dotnet run -- --urls http://127.0.0.1:5180
```

`bun dev` in `src/Shopper.Web` reloads pages as you edit. To set up a till, open **Tills**, get a code, and run:

```bash
cd src/Shopper.Desktop && dotnet run
```

`SHOPPER_TILL_HOME` gives a till another folder, so several can run on one computer.

## Test

Install PostgreSQL 18 client tools (`pg_dump` and `pg_restore` on PATH) for backup recovery. On Linux
install EGL, GLES, Mesa, Xvfb and XRandR for the native window tests. From `v2/`, build the web pages
before the .NET tests. The box needs the Vite manifest even when a test signs in over HTTP without
opening Chromium. Stop the Vite dev server first.

```bash
(cd src/Shopper.Web && bun install --frozen-lockfile && bun run build)
docker compose -f compose.test.yaml up -d --wait && dotnet run -c Release --project tests/Shopper.Tests
```

For an existing local disposable PostgreSQL 18 instance, set `SHOPPER_TEST_POSTGRES` to its Npgsql connection
string without a database name and omit the Compose step. The tests create private databases.
Follow [the fixture guide](docs/day4/verification.md) for Chromium, signed licences, published tills,
Linux rollback and Windows printers. A single demo shop cannot run all the browser scenarios.

## Install a box

```bash
cp .env.example .env
```

Fill in the password and the box's fixed address, then:

```bash
docker compose up -d --build
```

Caddy signs the shop's certificate itself. Browsers must be told to trust `https://<box>/ca.crt`; a till does it during set-up.
For Paystack, set `SHOPPER_PAYSTACK_KEY` in `.env`. The box can check a payment from behind a shop’s router.
For immediate updates on a reachable box, register `https://<box>/api/webhooks/paystack` with the provider and set
`SHOPPER_PAYSTACK_WEBHOOK_SECRET`. Shops using Hubtel need their [merchant and callback settings](docs/day3.md#hosted-services).
The provider chosen when the payment started stays with that payment until it is resolved.

A till prints once **Settings** names its printer: by network address, Windows printer name or serial port.

Back up three volumes: `postgres` (the record), `caddy` (lose it and every till is set up again) and `keys` (lose it and
everyone signs in again).
