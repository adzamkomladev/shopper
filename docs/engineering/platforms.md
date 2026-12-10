# Cloudflare and Rivet: one implementation, two platforms

Use what each platform does natively instead of building it ourselves. Keep the business logic
identical on both. The cloud version uses Cloudflare to the full, and the on-prem box uses Rivet to the
full. Both call the **same shared functions**, so behaviour cannot drift.

## The pattern

1. Write the behaviour once as a plain function in a domain package (`core`, `api`, `sync`). It takes
   its dependencies as ports or Drizzle and its input as a Valibot-validated value.
2. Each adapter is a thin shell that receives the platform event (DO method, actor action, workflow
   run, queue batch), builds the dependencies, and calls the function. A shell over ~20 lines is
   doing business logic in the wrong place.
3. `packages/conformance` proves both shells behave the same.

```ts
// Sketch of packages/core/src/store-day.ts: written once, run by Cloudflare Workflows AND Rivet Workflows
export async function runStoreDay(workflow: Workflow, deps: StoreDayDeps, input: StoreDayInput) {
  await workflow.sleepUntil("open", input.opensAt);
  const shift = await workflow.step("open-day", retry.standard, () => openDay(deps, input));
  await workflow.sleepUntil("close", input.closesAt);
  await workflow.waitFor("z-report", "z-report.approved", HOURS_12);
  return workflow.step("close-day", retry.standard, () => closeDay(deps, shift));
}
```

The `Workflow` port (`packages/ports/src/workflow.ts`) defines `step`, `sleep`, `sleepUntil`,
`waitFor`, `send` and `compensate`. `adapters/cf` binds it to a `WorkflowEntrypoint`
(`step.do`, `step.sleep`, `step.sleepUntil`, `step.waitForEvent`). `adapters/box` binds it to a
Rivet workflow. The live example of this pattern is `nextStoreSequence()`, which is shared by the
`StoreSequencer` Durable Object and `boxSequencer()`. The first real workflow is `runPriceChange()`
(`packages/core/src/workflows/price.ts`): `PriceChangeWorkflow` runs it on Cloudflare and
`boxPriceChange()` on the box (Rivet Workflows when `RIVET_ENDPOINT` is set, the memory engine otherwise).

- Start workflows through a `WorkflowLauncher` (one per kind). `start` only acknowledges the launch;
  starting an existing instance id is a no-op on both engines. Ids must pass
  `workflowInstanceIdSchema` (Cloudflare's rule: letters, digits, `-`, `_`, at most 100 characters).
- Launch inside the command that creates the business row. If that transaction rolls back, the flow
  finds nothing and closes its `workflow_run` instead of sleeping. Money-moving MoMo is the narrow
  exception: commit the audited payment intent before acknowledging its launch, so an immediate
  provider charge can only run against a committed intent. The till reserves its UUID reference
  before HTTP; a failed launch returns 503 and a retry of that same reference resumes launch,
  without creating another intent or charge. Unresolved intents remain readable for recovery.
- Step outputs are JSON and checkpointed through `defineCommand`, so a retried step resends the same
  envelopes. A flow that runs out of retries records `failed` before it throws.
- The `Realtime` port: device ids are UUIDv7, cursors are store sequences (`sequenceSchema`), one
  socket per device, replay in sequence order from a bounded log, and deliveries run one at a time.
  A failing handler drops that subscription; the subscriber reconnects from its cursor.

## Feature map

| Concern                        | Cloud: Cloudflare                                                                           | On-prem: Rivet / Bun                                                                 | Shared code                                                       |
| ------------------------------ | ------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------ | ----------------------------------------------------------------- |
| HTTP API                       | Workers + Hono (`apps/edge`)                                                                | Hono on Bun’s native server (`apps/box`)                                             | `@shopper/api`                                                    |
| Portal (Start SPA mode)        | Static shell on Workers Static Assets; one Worker for `/api/*` + `/_serverFn/*`             | Embedded in the box binary                                                           | `@shopper/backoffice`                                             |
| Customer shop (SSR)            | TanStack Start on Workers (`shopper-shop-<stage>`), service binding `API` to the API Worker | (v1.5 online orders)                                                                 | `apps/shop`                                                       |
| System of record               | Neon PostgreSQL via **Hyperdrive**                                                          | PostgreSQL 18                                                                        | Drizzle + `@shopper/db-pg`                                        |
| Cache, short-term store        | **D1**                                                                                      | SQLite inside Rivet actors                                                           | `@shopper/db-sqlite` + Cache port                                 |
| Rarely-changing config         | **KV**                                                                                      | Box config file / PG                                                                 | `@shopper/config`                                                 |
| Blobs (images, archives, PDFs) | **R2** (unstorage)                                                                          | RustFS (S3) or fs (unstorage), mirrored to R2 nightly                                | Blobs port                                                        |
| Hot coordination (5 classes)   | **Durable Objects**, SQLite storage + alarms                                                | **Rivet actors**: state, SQLite, `schedule`, actions                                 | Sequencer / Lane / StockHold ports                                |
| Till realtime (StoreHub)       | DO **WebSocket hibernation**                                                                | Actor **connections + events/broadcast**                                             | Realtime port                                                     |
| Business processes             | **Workflows** (`sleep`, `sleepUntil`, `waitForEvent`, retries)                              | **Rivet Workflows** (steps, timers, queues, rollback)                                | Workflow port                                                     |
| Fire-and-forget fan-out        | **Queues** + dead-letter queue                                                              | Rivet actor **queues**                                                               | Queue port                                                        |
| The one watchdog               | One **Cron Trigger**                                                                        | One Rivet **cron job / schedule**                                                    | Scheduler port                                                    |
| Till storage and secrets       | Electron `safeStorage` (DPAPI) seals the SQLCipher key and device token                     | same (the till is identical)                                                         | SQLite3 Multiple Ciphers, `register.secret`                       |
| Receipt PNG/PDF                | **Browser Run** `quickAction` (cloud) · Electron `printToPDF` (till)                        | Satori → resvg-wasm → pdf-lib in the binary                                          | Renderer port + receipt JSON                                      |
| Abuse protection               | **Turnstile** on public shop forms; one **Rate Limiting** binding per policy                | `boxRateLimiter` in process (one box process; see Day 36 below)                      | RateLimiter port, policies in `ports/limits.ts`                   |
| Secrets                        | `cf workers secrets` / **Secrets Store**                                                    | Sealed box config, never in the repo                                                 | `@shopper/config` reads both                                      |
| Logs and traces                | **Workers Logs + Traces** (enabled in `cloudflare.config.ts`) , structured JSON             | Rivet **inspector** + **OpenTelemetry** for actors and workflows                     | One log shape: `{ event, orgId, storeId, ... }`                   |
| Usage metrics                  | **Workers Analytics Engine** (requests, sales count per tenant)                             | Local counters in PG                                                                 | Never used for reports                                            |
| Releases                       | **Versions + gradual deployments**, staging env                                             | Signed binary + migration on start                                                   | [deployment.md](deployment.md)                                    |
| Shop move (Day 42)             | **Workflow** `ArchiveImport` (binding `ARCHIVE_IMPORT`) imports a box's archive             | **Rivet Workflow** `CloudMove` seals, uploads, commits; `ArchiveImport` too (Day 43) | `runArchiveImport`, `runCloudMove` ([migration.md](migration.md)) |

### The portal Worker

Portal = TanStack Start in SPA mode: a prerendered static shell served by Workers Static Assets; one Worker runs only for `/api/*` (the shared Hono API through native Hyperdrive, D1, R2, Durable Object and Workflow bindings) and `/_serverFn/*` (host-only server functions). Backoffice data stays on the shared API so the box SPA and Electron reuse it.

- `cloudflare.config.ts` sets `assets.notFoundHandling: "single-page-application"` and
  `runWorkerFirst: ["/api/*", "/_serverFn/*"]`, so documents and static files never start the
  Worker. Every other binding (Hyperdrive, D1, R2, queue, Durable Objects, Workflows) sits on the
  same Worker.
- Durable Object classes are declared in `cloudflare.config.ts` `exports` (`exports.durableObject({ storage: "sqlite" })`), never `migrations`: the deployed Workers use the declarative exports flow
  and Cloudflare rejects a switch back to migrations (code 100403).
- `worker.ts` stays thin: `cloudflarePortalContext(env)` from `@shopper/adapters-cf/portal` returns
  the request context (`portalRuntime`, `portalHost`, `portalHealth`). Bindings never leave the
  adapter, so `apps/portal` imports no `cloudflare:*` module.
- Server functions (`apps/portal/src/functions/`) are host-only: build info and a binding health
  check. Business data always goes through `/api`.
- `vite build` prerenders the shell by previewing the built Worker (`spa.prerender.outputPath:
  "/index"` emits `dist/client/index.html`). Workerd does not inherit the build process's
  environment, so a small plugin in `vite.config.ts` writes a preview-only `dist/server/.dev.vars`
  that tells Start it is prerendering; deployment tooling never ships that file, and the preview
  does not open the remote `IMPORTS` bucket.

The shop (`apps/shop`) is TanStack Start rendered on Workers. Its Worker forwards only
`/api/shop/*` to `shopper-edge-<stage>` through the `API` service binding (`serveShop` in
`@shopper/api/shop`); `cloudflareShopContext(env)` keeps the binding inside the adapter. The sign-in
page is server-rendered with the shop's name (`readShop`, the one server function). Account and
receipt pages are `ssr: false` and fetch in the browser, so personal data is never rendered on the
server. Sign-in codes go out as `shop.otp` messages on the notifications queue, sent by Arkesel.
Online-order receipts are rendered once (`renderSaleReceipt` in `@shopper/assets`) with the
`Renderer` port, stored next to till PDFs and linked as a verified asset; viewing a receipt never
renders it.

Before using a Cloudflare product that is not in this table, load the `cloudflare` and
`workers-best-practices` skills (Claude) or check the Cloudflare docs MCP. For Rivet, check
`https://rivet.dev/llms.txt` or the context7 MCP. Never rely on memory for platform APIs.

### Rivet version

The box targets **Rivet 3.0**: `rivetkit` `3.0.0-preview.3` (the npm `next` tag) and the
`rivetdev/engine:3.0.0-preview.3` image. Pin both to that exact version, never `@next`, `latest` or
a range, and move them together. 3.0 is one stateless engine binary whose only dependency is an
object store, which can be the box's disk; each actor gets its own SQLite. It keeps the 2.x SDK and
protocol, so the adapter code is the same on either line. What 3.0 drops (multi-region, serverless,
ACLs) the box does not use. It is a preview: bump it deliberately, re-run conformance on each bump,
and move to the stable 3.0 release as soon as it ships.

The 3.0 engine is configured differently from 2.x (`tooling/docker/compose.dev.yml`):
`storage.log_directory` for the local log, `object_storage.primary.file_system.path` for the cold
store, and `storage.auto_provision_partitions` so a single node creates its own storage partitions.
Without that flag the API answers `routing_unavailable`. 2.x's `file_system` key is rejected, and
the 3.0 engine starts on its own `rivet3-data` volume rather than a 2.x data directory.

### The box on Rivet (Day 36)

`RIVET_ENDPOINT` (with `RIVET_TOKEN`, `RIVET_NAMESPACE`, default `default`, and `RIVET_POOL`, default
`shopper-box`) puts the box's workflows and notification queue on the engine; without it they run on
`memoryLaunch` in process, which tests and development use. `rivetHost` (`adapters/box/src/rivet/host.ts`)
is one runner per process with one generic `flow` actor keyed `[kind, instanceId]`; each launcher kind
registers its shared `run*` function, and `runRivetFlow` binds the Workflow port to the actor's workflow
context:

- Rivet suspends a run by throwing (`SleepError`, `MessageWaitError`, …). The adapter never lets one
  reach shared code: the shared promise stays pending and the run is rejected instead, so a catch-all in
  `runPriceChange` or `runMomoPayment` never mistakes a suspension for a failure.
- Rivet never retries a step (`maxRetries: 0`): the port's `RetryPolicy` runs inside the step and a final
  failure is stored as data, then rethrown with its name, so it replays identically.
- Events are queue messages; `deliver` enqueues them from inside the actor, so an event sent before the
  wait (or before the start) is kept. A loop kind (`kyb`, `account`, `statement-schedule`) answers a start
  while it runs with one more pass.
- The notification queue (`launchQueue`) is a one-shot workflow per envelope id: each delivery a step,
  each retry wait an engine sleep. The watchdog (`boxWatchdog`) is one workflow per day that sleeps to
  23:59 UTC, fires and starts the next day's, so a firing missed while the box was off runs on boot.
- A runner that dies is replaced after about 45 s (the engine's lost-runner timeout); its actors resume
  from their last finished step in the next runner. `tests/integration/ports/rivet.test.ts` proves it
  with a SIGKILL.
- **Lane, StockHold, RateLimiter and StoreHub stay in process on the box.** Lane and StockHold rebuild
  from PostgreSQL at boot, so an actor adds no durability; RateLimiter and StoreHub sit on every request
  and socket of the single box process, where an engine round trip is pure latency. Revisit if the box
  ever runs more than one process.

### Box services (Day 37)

- **Conformance.** Every port the production box uses passes the shared cases: SQLite cache and the
  PostgreSQL sequencer in `portConformance` (`ports/conformance.test.ts`), RustFS blobs in
  `blobsConformance` (`ports/uploads.test.ts`), the queue in `queueConformance` on memory and Rivet
  (`ports/queue.test.ts`), and the Workflow contract on Rivet in `ports/rivet.test.ts` (the generic
  `workflowCases` drive a handle from outside a run, which only the in-process twin has).
- **Licence** (`lic/1`, `@shopper/core/licence`, `apps/box/src/licence.ts`): Ed25519 through WebCrypto,
  no dependency. The box checks in each night from the watchdog with a licence-signed request to the
  cloud's public `POST /licence/confirmations` (edge secret `SHOPPER_LICENCE_SIGNING_KEY`, the issuer's
  private JWK); an owner can `POST /licence/checks` (billing.manage). Ladder from the last confirmation:
  30 days warns, 60 makes the back office read-only through `readOnlyGuard`; device principals pass, so
  tills never lock. `maintenanceUntil` is shown, never consulted. The box's Billing page is its licence.
- **Licence-signed requests** (`signedRequest`/`verifySignedRequest`): the licence, the time and an
  Ed25519 signature by the key the licence names over method, path, time and the body's SHA-256; 5
  minutes of skew. The v1.5 relay uses the same identity.
- **Backup** (`apps/box/src/backup.ts`, timer in `apps/box/deploy/systemd/`): counts and `pg_dump` in one
  exported snapshot, `pg_restore` into a scratch database, the same counts or nothing is uploaded, then
  `age` to Shopper's recipient and `rclone copyto` the R2 remote. The box never holds the age identity.
- **Egress** (`apps/box/src/egress.ts`): on Bun the box's `fetch` reaches seven hosts — Paystack, Hubtel
  (two), Arkesel, Maileroo, the GRA SDC and the licence server — plus configured storage/engine hosts and
  `SHOPPER_EGRESS_ALLOW`; loopback, private LAN and `.local` always pass.
- **mDNS and LAN TLS**: Avahi answers `shopper.local` (`deploy/avahi/shopper.service`); Caddy's internal
  CA serves it (`deploy/Caddyfile`), with the root at `/ca.crt`. A till whose upstream is `.local` or an
  address pins that root at first run and starts its host with `NODE_EXTRA_CA_CERTS`
  (`apps/till/electron/src/trust.ts`).

### The sealed box (Day 38)

- **Boot gate** (`apps/box/src/release.ts`): the folder named by `SHOPPER_RELEASE_DIR` (default `/opt/shopper/current`) must
  match its signed `rel/1` manifest, including the Rivet engine, and `process.execPath` must be that folder's `shopper-box`.
  Then `migrateBox` (`apps/box/src/boot.ts`) runs the embedded migrations and records the version.
- **A/B slots**: `/opt/shopper/slots/{a,b}`, `current` a symlink. The box (user `shopper`) unpacks and verifies an update in the spare
  slot and writes `apply.json`; `shopper-update.path` starts `shopper-apply` (root), which switches the symlink, restarts the
  box and switches back if `/api/health` is not up in 90 s. The box never switches slots itself.
- **Update routes** (`GET /updates`, `POST /updates/install`, `POST /updates/cancel`, `billing.manage`) exist only where a host injects
  `updates` (the box, with the release key built in); the cloud mounts none. `Install after closing` is the `box-update` workflow in
  `@shopper/core/release` (`sleepUntil`, then the same stage as Install now, a `workflow_run` row and `box.update.*` audit entries);
  one schedule at a time, cancelled by removing `scheduled.json`, which the flow checks when it wakes.
- **First boot** (`apps/box/src/install.ts`): `GET/POST /install` while the database has no shop; `box.install` (`@shopper/auth`)
  creates the shop, its first store and its owner in one transaction. `SHOPPER_SINGLE_SHOP=1` makes the only shop the tenant.
- **Workflow engine in the binary**: `rivetkit` loads its native addon by a computed name, so `tooling/build/rivet.mjs` rewrites that
  one line for the sealed build and `bun build --compile` embeds the addon. If a rivetkit upgrade changes the line, `sealed.test.ts`
  (`shopper-box doctor` on Rivet) fails.

### Box failure drills (Day 39)

Each failure the box must survive has a test that causes it for real:

| Drill                                     | Test                                                           | Proves                                                                        |
| ----------------------------------------- | -------------------------------------------------------------- | ----------------------------------------------------------------------------- |
| Box killed mid-trade (SIGKILL)            | `tests/integration/box/drills/kill.test.ts`                    | Two registers keep selling, every sale lands once on restart                  |
| Rivet engine crashes mid-batch            | `tests/integration/box/drills/engine.test.ts`                  | Engine restarts, books whole, new workflows run                               |
| Spare box restored from last night's dump | `tests/integration/box/drills/restore.test.ts`                 | Registers replay what the dump missed; no receipt number twice                |
| LTE down 48 h                             | `tests/integration/fiscal/lte.test.ts`                         | An SDC never reached never dead-letters a document; queue drains in order     |
| Licence expiry ladder                     | `tests/integration/licence/readonly.test.ts`                   | valid → grace (day 30) → locked (day 60); tills keep selling                  |
| Update fails after a migration            | `tests/integration/box/{apply,rollback}.test.ts`, machine test | Switch back, restore the pre-update dump, report why                          |
| systemd restarts, LAN till feed           | `tests/integration/installer/install.test.ts` (machine)        | Killed units come back; `/till/updates/<channel>/<file>` served through Caddy |

The drills run in the `heavy` test project; the machine test in `machine`.

### The relay (v1.5 Day 46)

An on-prem shop sells online through a cloud **relay org** (`org.mode = 'relay'`, id = the box licence's `org`). The
box never serves the store: it calls the cloud's `/relay/*` routes (mounted where `licenceSigningKey` is set) over its
own outbound connection, licence-signed like its check-in. `@shopper/core/relay` owns the access check
(`relayAccess`), the heartbeat, the order inbox (Day 50, below) and `relay.publish`; platform
staff enrol, switch the add-on and revoke through `/platform/relays`. Business code only; no adapter or port is
involved. See `security.md` for the lock and refusals.

**The Publisher (Day 47)** is the box side of `relay.publish`. It is a loop Workflow, not a sixth coordination
class: `runRelayPublisher` (`@shopper/core/relay`), started by `boxRelayPublisher` (`@shopper/adapters-box`) with
`{ loop: true }`, instance id = the org id. `apps/box/src/relay.ts` boots it only for a licensed box with
`SHOPPER_LICENCE_URL`, and every request goes out through `BoxLicence.send`, so it is signed.

- **What goes up** is `relayProjection`, field by field: stores and branches (id, name), each branch's
  `branch_fulfilment` (pickup, delivery, fee, hours, slots: what the store's checkout offers), categories (with
  `online_visible`), products visible online and not archived (with their photo's digest), and their prices in force
  or starting later. The relay reads its copy with the same function, which is how the tests prove the two are equal.
- **Photos (Day 48)** are content-addressed on the relay: one `asset` per digest, key
  `receipts/products/sha256/<digest>`. Before a batch names a digest, the box offers it on `POST /relay/images` (`offerRelayImage`, `@shopper/assets`). The
  relay answers `{assetId}` when it already holds those bytes, or registers the photo once and adds an upload grant;
  only then does the box PUT the bytes, read from its own Blobs, straight to storage. `relay.publish` links a photo
  only after checking the stored bytes against the digest (once; `asset.verified_sha256`), and refuses the batch with
  409 otherwise, so the Publisher retries. The same photo on two products, or a renamed product, uploads nothing.
- **Availability (Day 49)** is the last kind: per online product, each branch's on hand less live holds less the
  shop's buffer (`org.online_buffer`, thousandths, set on the box's Online Orders card), floored to a step of
  0, 1, 2, 3, 5, 10, 20, 50, 100 … 10 000 units (`relayAvailability`). Flooring means the relay never offers more than
  the box has, and the row only changes when a step is crossed, so 100 sales send a handful of rows. A drop at any
  branch goes at once; a rise once the row's last publish (`relay_published.published_at`) is 30 s old. For this kind
  `relay_published.hash` holds the figures last sent, not a digest, so the next run can tell a drop from a rise.
  The relay keeps it in `online_availability` (relay lock), and `availableOf` adds it to on hand, so the store, cart
  and holds need no relay branch. Weighed goods under one unit floor to 0 and are not offered online.
- **What changed** comes from a diff, not the till feed (`store_change` is per store and carries no categories or
  visibility). `relay_published` keeps the hash of every row the relay acknowledged. A run sends rows whose hash
  differs, re-sends a product that left the projection as `onlineVisible: false`, and records each batch's hashes
  once the relay answers 200. An empty table means a full snapshot.
- **Batches** hold at most 500 rows of a kind, parents first (stores, branches, fulfilment, categories, products,
  prices, availability). A retried batch changes nothing on the relay.
- **When it runs:** after any successful catalogue, store, branch, fulfilment or stock write (the `wakePublisher`
  middleware), after a till push with accepted sales, when the Online Orders settings save (`PUT /settings/online`), and
  on boot and every minute (the heartbeat's clock). Scheduled prices need no wake: future prices
  are already published, and the store prices by the time of the request.
- **Tax profile and rules (Days 51–52):** the `shop` row carries the box's TIN, VAT registration, price mode and every
  `tax_rule` (ids and all). The relay replaces its rules with that set, so checkout and the box's acceptance check price
  with the same rules; a relay org is provisioned with none of its own. `tests/integration/relay/parity.test.ts` holds
  the cloud's quote equal to the box's for 250 seeded baskets, before and after the box changes its rule and price mode.
- **Protocol (Day 52):** every request names the box's protocol in its signed path, `?protocol=publish/N`
  (`RELAY_PROTOCOL`, now 1; none means 1). A relay speaks its own version and the one before (`relayProtocol` on
  `createApi`); anything else is a 426 with the reason, answered before the signature is spent. Bump the version when a
  body's shape changes incompatibly, and keep the previous shape working on the relay until boxes are updated.
- **Failures** (of a batch or the heartbeat): 401, 402, 403 or 426 records the reason in `org.relay_error` and ends the run. A network error or 5xx
  records it and retries after 1 minute, doubling to 15 minutes; any wake cuts the wait short.
- **The switch:** `org.online_orders`. Switching it on forgets `relay_published`, which forces a fresh snapshot.
  This is also how to repair a relay that lost its copy.

**Heartbeat and pause (Day 49).** Every 60 s `apps/box/src/relay.ts` calls `relaunch()`, starting (or waking) the
Publisher for each org with Online Orders on. Every Publisher run ends by POSTing `/relay/heartbeat`
(`relay_box.last_seen_at`; liveness, no audit row), but only after `publishPending` went through, and inside the one
run per org, so a beat never races a publish. A box back from an outage therefore never
reopens ordering on stale stock, and one whose publishes keep failing stays paused. A plain timer,
not a workflow: it is liveness, not business logic, and keeps no step history. On the relay `orderingPaused` is true
when the box has been silent 5 minutes (or never beat) while the branch is inside its opens–closes: `GET
/shop/:code/fulfilment` answers `paused: true`, the checkout says "Online ordering is paused" and keeps the cart (it is
the browser's), and `placeOrder` refuses with `OrderError("paused")`. Out of hours nothing pauses; a cloud shop never does.

**Health, residency and purge (Day 53).** The heartbeat body is `{ publishLagMs }`: how long that run took from its
start to the beat, by the box's clock (so no skew), stored on `relay_box.publish_lag_ms`; `/relay/publish` stamps
`relay_box.last_published_at`. Both are liveness, no audit row. `GET /platform/relays` (`relayHealth`, staff with
`platform.tenant.read`) lists every enrolled box with its heartbeat, lag, last publish, support end, add-on billing and
inbox depth (paid orders with `relay_acked_at IS NULL`, and the oldest's `paid_at`); the admin app's **Relays** page
(key L) shows it, refreshed each minute, with the add-on switch. The daily watchdog, given `appVersion` (the Worker's
cron passes it; the box has no relay orgs), calls `purgeRelayOrders` for each relay org: no new cron, no workflow, as
it waits on nothing.

**Order inbox (Day 50).** Paid online orders reach the box on the same Publisher run, not a separate actor (the
relay gives the box 10 minutes to decide; the run comes at least every minute). A run is: take orders → decide →
publish → tell → heartbeat (`relay/inbox/box.ts`).

- **Take:** `GET /relay/orders` (`relayInbox`) answers up to 100 orders in `paid` with `relay_acked_at IS NULL`,
  oldest payment first, with their lines (paid `price_id`, tax snapshot), slot, customer and receipt. No placement
  cursor: orders are paid out of placement order. The box inserts them as its own `online_order` rows, same ids,
  `channel = 'relay'`, `ON CONFLICT DO NOTHING`, so a redelivered order is processed once (`relay.orders.received`).
- **Decide** (`relay.order.decided`, per order): `reserveStock` at the branch, holds expiring a day after the slot.
  Short → `refunded`; otherwise `accepted`, and `checkPrices` re-quotes the lines with `quoteCart`: any line whose price
  version or gross differs goes in `online_order.price_check`. The customer always pays what they paid; the pick
  screen shows the changed lines.
- **Tell:** every `online_order_event` of a relayed order with `relayed_at IS NULL`, in order, plus the ids still open,
  go to `POST /relay/orders/events` (`applyRelayEvents`). The first event acks the order. `accepted` →
  `acceptStoreOrder`; `refunded` → `declineStoreOrder` while paid, `cancelStoreOrder` after; `picking`, `ready`,
  `out_for_delivery`, `completed` → `relay.order.moved` (status, event, the shopper's SMS) and the workflow's
  `picked` / `handed_over`. A status the order already passed is skipped. The answer names the orders the relay has
  refunded (its own timeouts); the box ends those with `relay.order.cancelled` and frees their holds.
- **Why publish comes before tell:** the relay's payment took the goods off its shelf (a sale movement). Once acked,
  `availableOf` leaves those movements out, because the box's published figure carries its hold. Publishing first means
  the relay briefly counts the order twice (shows less), never zero times (shows more).
- **On the box** a relayed order has no payment and no workflow: `/orders/*` sends no workflow events for it and wakes
  the Publisher; cancelling frees the holds (the relay refunds when told); hand-over turns the holds into sale
  movements; a short or substitute pick is refused; `deliverOrderStatus` never texts for it (the relay does).
- **Refunds tell the shopper:** `refundPaidOrder` queues `order.status` `refunded`, for cloud shops too.
- **A box offline mid-order (Day 52):** a relay order's workflow waits 30 minutes for the box
  (`RELAY_ACCEPT_WITHIN_MS`; cloud shops keep their 10-minute refund). Then `order.overdue` stamps
  `online_order.overdue_at` and queues `order.overdue` (an SMS: cancel for a full refund, or keep waiting), and the
  workflow waits for the box again until the slot ends, then refunds as `not_accepted`. Meanwhile the shopper's
  `POST /shop/:code/orders/:id/cancel` refunds the order (`refundPaidOrder` with `overdue`: paid and offered only) and
  wakes the workflow with `store.accepted { cancelled }`. The box never takes a refunded order.

**Customers, receipts and points (Day 51).** Shopper accounts of an on-prem shop live in its relay org (phone sign-in
there). Staff record consent on the box (`customer.online_shared_at`, `PUT /customers/:id/online`, not a till field).
After the catalogue publish, each run calls `shareCustomers` (`relay/customers/box.ts`): for every shared phone it runs
the box's own `readShopPoints` and receipt query, hashes the result (`relay_published` entity `customer`) and sends
what changed to `POST /relay/customers` (strict `relayCustomers` allowlist, 25 customers a batch); a customer no
longer shared, merged or archived goes as `withdrawn`. The relay replaces the copy in `relay_customer` /
`relay_receipt` (`relay.customers.published`); on a relay org `/shop/account/points` and `/receipts` read that copy
(no PDFs: they stay on the box). A relayed order is linked to the box customer with its phone on receipt (a new one
made from the order otherwise, `online_order.customer_id`). Relay orgs do not fiscalise at payment; the box records the
order's fiscal document from the relay's receipt at hand-over and its fiscal lane signs it.

Category visibility applies everywhere: `catalogue_public` hides a product whose category or department is hidden.

The relay org's catalogue tables, `branch_fulfilment` and `online_availability` are written only by `relay.publish` (the `relay_lock` trigger
checks `shopper.relay`), and its cloud back office only reads (`refuseRelayEdits`). Delivery zones do not exist (one flat
fee per branch) and store trading hours stay on the box: only the store-day workflow reads them.

## Rules that keep both sides honest

- **PostgreSQL is the record.** Every workflow step and every DO/actor write also writes its table
  and an audit row in one transaction, and updates `workflow_run`. Reports never read engine state.
- **No platform IDs in business tables.** No DO ids, no actor keys. Workflow instance id = the
  business key (for example `store-day_<orgId>_<storeId>_<date>`; Cloudflare instance ids allow only letters, digits, `-` and `_`), so both engines address the same
  thing.
- **Exactly five coordination classes**: StoreSequencer, StoreHub, FiscalLane, StockHold, RateLimiter.
  Ask before adding a sixth. Each exists as a DO and as a Rivet actor. StockHold is built (Day 32): one DO per
  org and branch (`STOCK_HOLD`) keeps only its next expiry and arms an alarm for it; PostgreSQL holds the holds.
  The box twin is an in-process timer. FiscalLane is built (Day 19): the DO keeps each store's queue in its
  SQLite and drains it with alarms; the box twin is the in-process `boxLane`, rebuilt from PostgreSQL at boot
  (see "The box on Rivet"). Both pass `laneConformance`.
- **Never poll and never put business logic on a cron tick.** A wait on people, partners or time is a
  workflow `sleepUntil` or `waitFor`.
- **The one watchdog** fires at 23:59 UTC (Accra keeps UTC all year): the edge `scheduled` handler
  (`59 23 * * *`, the only cron trigger) on Cloudflare, a chain of one workflow per day on the box
  (`boxWatchdog`, durable on Rivet). It only starts workflows: `audit-anchor` per org per day, and `store-day` per store
  for today and tomorrow (`runWatchdog`, `packages/core/src/workflows/watchdog.ts`), so a chain that died is
  restarted within a day. Starting an instance id that exists is a no-op, so a second firing is harmless. The
  work happens in the workflow.
- **The store day** (`runStoreDay`, `packages/core/src/workflows/day.ts`; `StoreDayWorkflow` on the `STORE_DAY`
  binding, `boxStoreDays` on the box) is one instance per store and shop date: `open` reads the store's hours
  (an edit applies from the next day), `sleepUntil` opening, `opened`, `sleepUntil` closing, then the Z-report
  reminder (only when a register sold after its last Z) and the owner summary go out by email, `sleepUntil`
  00:05 the next day, the nightly rollup, `close`, and the next day's instance. Every step is a
  `defineCommand` checkpoint, so a rerun replays its output and sends nothing twice. A new store starts its
  day when it is created; the box relaunches unfinished days on boot (a no-op on Rivet, which keeps its sleeps).
- **Rollups are a cache with a dirty bit.** `rollStoreDays` folds each store day into `report_sales`,
  `report_tender` and `report_product` and sets `store_day.rolled_at`; accepting a sale or refund for a day
  clears it. Reports read the rollup rows of rolled days `UNION ALL` the same fold over raw rows for the rest,
  in one repeatable-read snapshot, so they are always exact and fast where rolled.
- **Cache port: never read after write in the same request.** It is not a source of truth.
- **Cloud-only extras degrade gracefully.** If a Cloudflare feature has no box twin (Analytics Engine,
  Images resizing), the shared code must not depend on it. Put it behind an optional port, and have
  the box return the plain result.
- **Workers runtime rules:** stream unbounded bodies, tie async work to `ctx.waitUntil`, no module-level
  request state, generated `Env` types (`cf workers types`), `this.env` inside DO classes, compatibility
  date kept current with tests run on change.
- **Queues are push on Cloudflare and workflows on the box.** The port is `send` only; consumers are
  a `QueueHandler`. `cloudflareDeliver` settles every message exactly once and retries any the
  handler neither acked nor retried, so nothing is acked silently; the edge Worker's `queue()` export
  is the only consumer (DLQ `shopper-notifications-dlq-<stage>`). On Rivet the box runs `launchQueue`
  (a durable workflow per message); without it `boxQueue` retries on unref'd timers and loses its
  messages on a restart. Both log `queue.dead_letter` after `maxAttempts`. Both follow `NOTIFICATION_RETRY` (`@shopper/ports`); the edge
  trigger's `maxRetries` is `maxAttempts − 1`, pinned by `edge.test.ts`.
- **Serialization differs per transport** (Queues, Workflow step outputs, DO storage, WebSockets).
  Step outputs must be `Json` (the port enforces this). Check limits per API before sending large data.

## Registration and invitation workflows

`AuthWorkflow` is the cloud shell behind `AUTH_FLOWS`; `boxAuthFlows` is the on-prem
launcher. Both run `runAuthFlow` from `@shopper/auth`, using business UUIDs as instance IDs.
The launcher port delivers typed events as well as starting instances. `auth-action` carries
only `retry` or `completed`; passwords and secret links never enter workflow parameters,
step outputs or audit records.

Public registration uses the dedicated registration tables until completion. Its verification
link expires after 24 hours and invitation links after seven days. Links are reconstructed with
purpose-separated HMACs using `SHOPPER_LINK_SECRET`; only their digests are stored.
Registration's separate resend capability cannot verify email. Maileroo delivery uses the same
fetch client on both platforms; PostgreSQL checkpoints retain success/failure for management.
An explicit requester retry or invitation reissue recovers a delivery failure without polling.

On Rivet the box's waiting instances survive a restart; on the memory engine they do not. Either way
deadlines and consumed/replaced/cancelled state remain in PostgreSQL and are checked on every request. LAN invitation setup works without WAN
and does not mark the new account's email verified.

### Till realtime transport (Day 9)

`/sync/live` authenticates the Bearer token and device header before upgrading. The cloud forwards
the trusted device scope to the hibernating StoreHub; the box shares one in-process realtime hub
with its Bun WebSocket and price workflow. It stays in process on Rivet too: one box process holds
every socket, so an actor would add an engine round trip and no durability.

Store feed commands send `store.changed` nudges after commit. Nudges contain only sequences;
PostgreSQL pull remains authoritative. Transport fallback is the exception to the no-poll rule:
a disconnected till pulls and reconnects after 30 seconds, with backoff capped at five minutes.
A healthy idle socket also pulls every five minutes to repair lost nudges. These timers repair
transport delivery; business processes still use Workflows.

Direct browser asset uploads are managed by `@shopper/assets` and use presigned PUT to R2/RustFS. Imports, till receipt PDFs (`receipts/` keys, own bucket) and generated snapshots have separate policies; no upload bytes pass through Hono. Blobs supports bounded reads for integrity validation immediately before processing. Server-generated objects retain the existing R2/filesystem paths; an unavailable S3 upload store fails rather than proxying bytes. See [assets.md](assets.md).

### Till update feed (Day 27)

The till update feed is static files in R2 (`shopper-till-releases`), read by electron-updater's generic provider
over the bucket's custom domain; no Worker serves it. `tooling/till/feed/store.ts` writes it through the S3 API with
aws4fetch (`SHOPPER_TILL_RELEASE_*`), so the release tooling runs against RustFS in tests. The policy (channel and
minimum version) comes from PostgreSQL through the sync handshake, not from the feed. A register on a box (Day 39) takes the
feed from the box instead: the box's handshake carries `updateFeed` (`/till/updates`), and the box serves
`<channel>/<file>` from `till/<channel>/` in its running slot, so the shop needs no internet to update registers.

## KYC workflow

`KycWorkflow` is the cloud shell behind `KYC_FLOWS` (`shopper-kyc-<stage>`); `boxKycFlows` is the on-prem
launcher on `memoryWorkflow`. Both run `runKyc` from `@shopper/auth/kyc`, one instance per case (instance
id = case id, `workflow_run.type` = `kyc`). `cloudflareFlow` (`adapters/cf/src/workflows/flow.ts`) is the one
adapter from a Cloudflare `step` to the `Workflow` port; the momo, auth and KYC shells all use it.

Events carry only `{action}` and only wake the flow: it reads the `kyc_case` row, so a lost event or timer is
caught up at the next deadline, and a late answer is refused from the row's deadlines (OTP 10 minutes, at most 3
sends, 5 attempts, a 7-day decision window). The OTP is derived from the link secret and the send number, so a
retried SMS repeats the same code; only an HMAC digest is stored. An ID number is reduced to a mask and an HMAC
fingerprint before any command runs. Neither the number nor a code reaches an event, step output, audit row or log.
The edge needs `KYC_FLOWS`, `ARKESEL_API_KEY`, `ARKESEL_SENDER` and `SHOPPER_LINK_SECRET`; without them the KYC
case routes answer 503. On the memory engine box timers are lost on restart and PostgreSQL deadlines decide; Rivet keeps them.

## Account and statement workflows (Day 17)

Three workflows now share `cloudflareFlow`, the one adapter from a Cloudflare `step` to the `Workflow` port (momo,
auth, KYC, account and statements all use it; a shell is about 20 lines):

| Workflow                     | Instance id | Binding (`<stage>`)          | Runs                                  |
| ---------------------------- | ----------- | ---------------------------- | ------------------------------------- |
| KYC (`runKyc`)               | case id     | `shopper-kyc-<stage>`        | OTP, ID step, decision, expiry        |
| Account (`runAccount`)       | customer id | `shopper-account-<stage>`    | interest, points expiry, tier notices |
| Statements (`runStatements`) | org id      | `shopper-statements-<stage>` | the monthly run and its fan-out       |

Each writes its own table and a `workflow_run` row in the same transaction as the step. Events carry only
`{action}` and wake the flow; it re-reads PostgreSQL, so a lost event or timer is caught up at the next deadline.
The account flow sleeps to `nextDue`, the statements flow to the org's run day using an interruptible
`waitFor("wake", timeout)`, which a settings change wakes. Statement delivery and tier notices run on the existing
notifications queue consumer (`apps/edge`); no new Durable Object, queue or port.

On the box the three run on Rivet, or on `memoryLaunch` without it, whose timers die with the process; so the box **relaunches on boot**
every account with anything due, every org with a monthly schedule (starting from the last period sent, so a missed
run day runs once) and every open KYC case. On Rivet a relaunch only wakes what is already waiting.

The edge needs `KYC_FLOWS`, `ACCOUNT_FLOWS` and `STATEMENT_FLOWS`; without them the routes that start a flow answer 503. The portal Worker serves the public `/statement/*` page from the prerendered shell.

## Notifications queue

Low-stock alerts and statements share one notifications queue. Statements pick SMS or email per delivery; a
low-stock alert is SMS only. On a box or Worker with only mail configured (no `ARKESEL_API_KEY`), a low-stock
message cannot be sent, so it is retried and then dead-lettered by design: nothing falls back to email. Configure
Arkesel wherever low-stock alerts are wanted. Statement PDFs are at most 366 days of entries and break into A4-height
pages; a statement link signs only with a link secret of at least 32 characters.

## Online order payments (Day 33)

One more shell per run, on the edge Worker and bound by the portal too (Paystack and Hubtel webhooks land on the portal):

| Workflow                          | Instance id | Binding (`<stage>`)             | Runs                                                                                             |
| --------------------------------- | ----------- | ------------------------------- | ------------------------------------------------------------------------------------------------ |
| Order payment (`runOrderPayment`) | payment id  | `shopper-order-payment-<stage>` | MoMo prompt (Paystack or the org's Hubtel), wait for the webhook until the hold ends, one verify |

- The shop's `POST /shop/:code/orders/:id/pay` writes the attempt (`order.payment.start`, amount copied from the
  order), opens Paystack's hosted checkout for a card (with the shop's payout subaccount and a return link to the
  order) and starts the attempt's workflow. One attempt is open per order; a different way of paying replaces it.
- A confirmation, from a webhook or from the workflow's verify, goes through one command
  (`order.payment.event`, deduplicated by `payment_event`). In time, it **pays and invoices the order in that same
  transaction**: receipt on the order, a pending `fiscal_doc` (`order_id`), the stock movement, the hold released as
  `fulfilled`, a balanced `order` journal entry and an `order.confirmation` queue message. The order workflow's
  `payment.settled` only wakes it. Late (order expired, cancelled, already paid, or its hold already freed) means
  money owed back: one `order_refund` row and an `order.refund` message.
- Compensation steps: a paid order the store does not accept within a day is refunded (`order.refund`: goods back,
  books reversed by a `reversal` entry, a credit note `fiscal_doc.order_refund_id`) and its Paystack refund is
  requested in the workflow's `refund` step. Late and duplicate payments are refunded by the notification consumer
  (`NotificationDeps.orderRefunds`). Hubtel has no refund API in our client: its refunds wait as `refund_due`.
- Box twin: `boxOrderPayments` (on the box's engine, like `boxOnlineOrders`).

## Order fulfilment and reviews (Day 34)

The online order workflow (`runOnlineOrder`, instance id = order id) now runs the whole life of a paid order:

```
held → wait payment.settled → paid → wait store.accepted (10 min; payload {declined?, cancelled?})
     → sleepUntil(slot start − 1 h) → pick_due (queues order.pick_due once, if still accepted)
     → wait picked (until the slot ends) → wait handed_over (24 h after the slot) → completed
```

- Missing a deadline compensates: `not_accepted` (10 min), `not_fulfilled` (slot over, nobody picked), `uncollected`
  (picked, not collected; restocked). A store's **decline** or **cancel** refunds in its own command and wakes the open
  wait so the run ends without a second refund. Waits that an action may have satisfied earlier (picked or handed over
  ahead of the pick hour) are read from the order, not waited for as an event, so a runtime that does not buffer events
  loses nothing.
- Store actions are commands, each with an audit row and a `online_order_event` (the shopper's timeline):
  `accepted`, `picking`, `order.pick` (one line), `picked` (finishing), `dispatched`, `handed_over`, `refund`
  (decline / cancel). `finishPicking` makes the **adjustment** in its own transaction: missing goods return to stock,
  substitutes leave it, one `order_refund` (`short_pick`) for the difference, a credit note `…-A` and (when a
  substitute is charged) an invoice `…-S` as pending `fiscal_doc`s (`adjustment_credit_id` / `adjustment_invoice_id`),
  and one balanced `order` journal entry sourced by the adjustment. A substitute is never charged more than the
  missing goods cost. A later full refund reverses every `order` entry of the order, account by account.
- `order.status` (ready / out for delivery / delivered) and `review.ask` are notification messages; each is told once
  (the event row and `online_order.review_asked_at` remember it). `order.pick_due` is published on the store's realtime
  channel (`NotificationDeps.realtime`).
- Review workflow (`runOrderReview`, instance id `review-<order id>`, binding `shopper-order-review-<stage>`, started
  by the hand-over route): sleep 48 h → ask (`review.ask`) → wait `review_submitted` (7 days) → screen → wait
  `moderator_decision` (30 days) when flagged → publish. A review given before the ask is screened without waiting.
- Box twins: `boxOnlineOrders` and `boxOrderReviews` (waits and sleeps on the box's engine: Rivet, or in process without it).
  Cloud: `OnlineOrderWorkflow` now also needs the `NOTIFICATIONS` queue, and the edge exports `OrderReviewWorkflow`
  (`ORDER_REVIEWS` on the edge, the portal and the runtime).

## Payments workflows (Day 23)

Four more shells on `cloudflareFlow`, each defined on the edge Worker and bound by the portal too:

| Workflow                      | Instance id                    | Binding (`<stage>`)           | Runs                                                           |
| ----------------------------- | ------------------------------ | ----------------------------- | -------------------------------------------------------------- |
| MoMo refund (`runMomoRefund`) | refund id                      | `shopper-momo-refund-<stage>` | provider refund, `refund.processed` wait (24 h), one verify    |
| Settlement (`runSettlement`)  | `settlement:<day>`             | `shopper-settlement-<stage>`  | fetch Paystack settlements, match by reference, flag lines     |
| Approval (`runApproval`)      | approval id                    | `shopper-approval-<stage>`    | SMS approvers, `manager_approval` wait (10 min), publish       |
| Billing (`runBilling`)        | `billing:<org>:<period start>` | `shopper-billing-<stage>`     | invoice and checkout, reminders at +3 and +7, read-only at +14 |

- Webhooks are idempotent: `payment_event` (unique per provider and event key) is inserted in the same transaction
  as the update, so a replay audits, sequences and publishes nothing. Hubtel callbacks are unsigned, so each one is
  confirmed through Hubtel's status API before it is applied.
- The watchdog also starts yesterday's `settlement` and each billing period falling due by tomorrow. A refund is
  started by the notification consumer after a MoMo-tender refund is accepted.
- The approval's decision reaches the till as `approval.decided` through StoreHub; the refund or discount that uses it
  marks the request consumed in its own transaction, so it redeems once.
- Paying an invoice restores access in the webhook at once; the billing workflow only stops dunning. On the box there
  is no billing workflow.

## Onboarding and KYB workflows (Day 25)

Two more shells on `cloudflareFlow`, defined on the edge Worker:

| Workflow                     | Instance id | Binding (`<stage>`)          | Runs                                                                |
| ---------------------------- | ----------- | ---------------------------- | ------------------------------------------------------------------- |
| Onboarding (`runOnboarding`) | org id      | `shopper-onboarding-<stage>` | verify reminders, catalogue mark, first-sale nudges at +1, +3, +7 d |
| KYB (`runKyb`)               | org id      | `shopper-kyb-<stage>`        | automated checks, `reviewer_decision` wait, subaccount, expiry      |

- The `onboarding` row and the `kyb_case` row are the record; events (`onboarding.event`, `kyb.notice`) go through
  the notifications queue after commit and only wake the flow, which re-reads PostgreSQL.
- The first accepted sale marks the shop `trading` in the sale's own transaction (an update guarded by
  `first_sale_at IS NULL`), so two tills selling at once mark it once; the workflow only stops the nudges.
- An approval opens the Paystack subaccount once: the stored code short-circuits any retried or replayed step.
- On the box the onboarding flow starts at the fixed-org owner setup with the email and KYB steps skipped. KYB is
  cloud control plane: the box serves no KYB routes and starts no case. `boxKybFlows` exists for parity and tests.
- The edge needs `ONBOARDING_FLOWS`, `KYB_FLOWS` and `PAYSTACK_SECRET_KEY`; without a launcher the event is retried
  on the queue and the rows still decide.

### The admin Worker

`apps/admin` is the portal's shape for Shopper staff: a prerendered SPA shell on Workers Static Assets and one Worker
for `/api/*`, serving the shared Hono API with the `/platform/*` routes on. Only members of the org named by
`SHOPPER_PLATFORM_ORG` with `platform.tenant.read` or `platform.kyb.review` reach them. It is cloud only and never
mounted on the box.
