# Shopper v2

A supermarket till for Ghana that keeps selling when the network is down. Two native programs and nothing else to install:

- **The box**: one process that serves the back office, the browser checkout, the tills' API, live updates, jobs and
  workflows. PostgreSQL holds the record.
- **The till**: a native window with its own encrypted store. It sells offline and sends each sale once.

The rules for working here are in [AGENTS.md](AGENTS.md). See [Day 1 evidence](docs/day1.md) and
[Day 2 progress and stock-count limitations](docs/day2.md).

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

```bash
docker compose -f compose.test.yaml up -d --wait && dotnet run -c Release --project tests/Shopper.Tests
```

`SHOPPER_BOX` and `SHOPPER_TILL` name published files to test in place of this checkout's builds.

For the Chromium checkout tests, start the box on port 5180 with a disposable demo database. The tests create registers,
record sales and refunds, and add an account payment. With the parent workspace's Playwright and Chromium installed,
run this from `v2/`.

```bash
../node_modules/.bin/playwright test -c tests/browser --workers=1
```

## Install a box

```bash
cp .env.example .env
```

Fill in the password and the box's fixed address, then:

```bash
docker compose up -d --build
```

Caddy signs the shop's certificate itself. Browsers must be told to trust `https://<box>/ca.crt`; a till does it during set-up.
Mobile money needs `SHOPPER_PAYSTACK_KEY` in `.env`. The box asks Paystack for each result itself, so it works behind a shop's
router. Where the internet can reach the box, set the webhook to `https://<box>/api/webhooks/paystack` and its secret in
`SHOPPER_PAYSTACK_WEBHOOK_SECRET`: results then arrive at once.

A till prints once **Settings** names its printer: by network address, Windows printer name or serial port.

Back up three volumes: `postgres` (the record), `caddy` (lose it and every till is set up again) and `keys` (lose it and
everyone signs in again).
