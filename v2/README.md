# Shopper v2

A supermarket till for Ghana that keeps selling when the network is down. Two native programs and nothing else to install:

- **The box**: one process that serves the back office, the browser checkout, the tills' API, live updates, jobs and
  workflows. PostgreSQL holds the record.
- **The till**: a native window with its own encrypted store. It sells offline and sends each sale once.

The rules for working here are in [AGENTS.md](AGENTS.md). What Day 1 proved is in [docs/day1.md](docs/day1.md).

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

## Install a box

```bash
cp .env.example .env
```

Fill in the password and the box's fixed address, then:

```bash
docker compose up -d --build
```

Caddy signs the shop's certificate itself. Browsers must be told to trust `https://<box>/ca.crt`; a till does it during set-up.
Back up three volumes: `postgres` (the record), `caddy` (lose it and every till is set up again) and `keys` (lose it and
everyone signs in again).
