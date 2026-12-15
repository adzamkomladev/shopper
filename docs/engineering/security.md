# Security: what protects a shop, and the rule each change keeps

Read this before touching sign-in, sessions, the runtime entry (`packages/api/src/runtime.ts`), a new
route, audit payloads or the till's local database. Every section names the test that holds it.

## Rate limits

One `RateLimiter` port (`packages/ports/src/limits.ts`) with a fixed policy table:

| Policy     | Limit       | Key                         | Covers                                                                         |
| ---------- | ----------- | --------------------------- | ------------------------------------------------------------------------------ |
| `auth`     | 5 per 10 s  | client IP, and email        | sign-in, sign-up, password reset, onboarding, invitation acceptance            |
| `public`   | 30 per 10 s | client IP                   | statement links, the shop-code lookup                                          |
| `enrol`    | 10 per 60 s | client IP, across all shops | till self-enrolment                                                            |
| `cashier`  | 20 per 60 s | shop and client IP          | cashier sign-in from a register (the per-user PIN lockout still applies)       |
| `otp`      | 10 per 60 s | client IP                   | "text me a code" on the shop's sign-in (each phone also gets 5 logins an hour) |
| `checkout` | 5 per 60 s  | client IP                   | placing an online order (each holds stock for 30 minutes), and paying it       |

- Cloud: one Cloudflare Rate Limiting binding per policy (`RATE_AUTH`, `RATE_PUBLIC`, `RATE_ENROL`,
  `RATE_CASHIER`, `RATE_OTP`, `RATE_CHECKOUT`), built from the table by `apps/edge/cloudflare.config.ts`, through `cloudflareRateLimiter`.
- Box: `boxRateLimiter`, an in-process fixed window. The box is one Bun process, so the count is exact.
  The Rivet `RateLimiter` actor replaces it on day 36.
- `serveRuntime` enforces it before routing (`enforceRateLimit`). A limited request gets `429` with
  `Retry-After`. A runtime with no limiter answers `503` on those routes: it fails closed.
- Better Auth's own limiter is off, so there is one mechanism.
- Tests: `tests/integration/security/ratelimit.test.ts`, and conformance against both adapters.

The cloud also spends a separate `checkout` budget per client IP for signing Box licences.
Only `billing.manage` can buy or activate one. Those writes are exceptions to the relay's
read-only back office. The purchase must belong to the signed-in org, and only the signed
Paystack webhook can mark it paid. Activation records the licence id and machine hash in
the audit chain, never the request code or signing material.

## Online order fulfilment (Day 34)

- Staff routes: `GET /orders` and `GET /orders/:id` need `order.read`; every step (`accept`, `decline`, `start`, `ready`,
  `dispatch`, `handover`, `cancel`, `PUT /orders/:id/lines/:lineId`) needs `order.fulfil`; `GET /reviews` and
  `POST /reviews/:id/decision` need `review.moderate`. `order.read` and `order.fulfil` are till-allowed, because the
  register's back office reaches the queue; `review.moderate` is not. A branch-scoped member reaches only their
  branches' orders, and another branch's (or shop's) order answers 404, never 403. All are in the tenant sweep.
- The shopper routes are public on purpose and authorised by the order's checkout key: `POST
  /shop/:code/orders/:id/cancel` (unpaid orders only) and `POST /shop/:code/orders/:id/review` (completed orders, one
  review). `GET /shop/:code/reviews` lists published reviews only. A wrong key answers 404 and spends the `public`
  budget (30 per 10 s per client IP), as an order read does.
- A review's text is screened (links, phone numbers, a small word list) before it is shown; flagged ones are hidden
  until a moderator decides. Reviews carry the shopper's first name only. Phone numbers in order texts and audit rows
  follow the existing masking.

## Lockout and manager unlock

- 5 wrong PINs or passwords lock that user for 15 minutes, in PostgreSQL and in the till's own SQLite.
- A `429` carries `lockedUntil`, so the till says "Try again at 14:35".
- Anyone holding the `staff.unlock` permission (data, granted with `cashier.pin.assign`) can clear the lock
  early:
  - back office: the Unlock action on the People screen (`POST /users/:id/unlock`)
  - till: Manager unlock (Ctrl+U) on the locked sign-in, approved with a manager's PIN, offline
- Unlock is a command with an audit row of the lock state before and after. Another shop's user is a 404.
- Tests: `security/lockout.test.ts`, `e2e/till/ui/signin/unlock.spec.ts`,
  `e2e/portal/users/unlock.spec.ts`.

## Sessions, cross-site requests and headers

- Session cookies come from Better Auth. Over https they are `__Secure-`, `Secure`, `HttpOnly` and
  `SameSite=Lax`. A session lasts 12 hours, and sign-out revokes it on the server.
- In cloud mode the shop is chosen by `X-Shopper-Org`, and auth is built for that shop alone. A cookie from
  shop A that names shop B resolves to no session.
- `refuseCrossSite` (`packages/api/src/middleware/hardening.ts`) lets an unsafe method through only when one
  of these holds; everything else gets `403`:
  - its `Origin` equals the base URL
  - it has no `Origin` but sends `Sec-Fetch-Site: same-origin`
  - it carries no cookie at all, like a device bearer call or a webhook
- `secureHeaders` sets these on every response except a WebSocket upgrade:
  - `nosniff`
  - `Referrer-Policy: no-referrer`
  - `X-Frame-Options: DENY`
  - HSTS over https
  - `Cache-Control: no-store` on authenticated requests
- The portal and admin static assets send `frame-ancestors 'none'` from `public/_headers`.
- Tests: `security/session.test.ts`, `tooling/cloudflare/portal.test.ts`.

### Shoppers (`apps/shop`)

- A shopper signs in with a six-digit code texted to their phone. The code is never stored or queued:
  it is derived by HMAC from the login id and the send number, and the login row keeps only a keyed
  digest. A login lasts 10 minutes, sends at most 3 codes and locks after 5 wrong ones; a locked or
  expired login means starting again. The reply to "text me a code" is the same for a phone the shop
  knows and one it does not.
- Turnstile guards "text me a code" when `TURNSTILE_SECRET_KEY` is set on the API Worker; the shop
  Worker serves the public `TURNSTILE_SITEKEY`.
- The session is a random 32-byte token in the `HttpOnly`, `Secure`, `SameSite=Lax` shop cookie; only
  its SHA-256 is stored. It lasts 30 days and sign-out revokes it.
- Every `/shop/account/*` route takes the shop from the session row, never from the request. An
  account sees only sales rung up to customer rows with its phone at that shop (and rows merged into
  them). Profile edits change the online account, never the shop's `customer` row.
- Paying an order (`POST /shop/:code/orders/:id/pay`) is public on purpose: the authority is the order's checkout
  key (404 without it), the amount is the order's gross and never the request's, and the `checkout` budget applies.
  Payment webhooks are believed only when Paystack's signature verifies, or, for Hubtel, when its status API agrees;
  an amount that differs from the attempt is refused with 400 and pays nothing.
- Tests: `tests/integration/shop/*` (sign-in, account, profile), `tests/integration/payments/orders/*` and the tenant sweep.
- The store (`/shop/:code/store`, `products`, `products/:id`, `images/:assetId`, `sitemap`) is public and
  read-only. It names the shop by code and takes nothing else from the request; it only shows what
  `catalogue_public` holds and answers 404 for anything else, including a hidden product's photo. Its replies are
  `public, max-age=60` (photo redirects 240 s, under the 300 s download grant).
- Guest checkout (Day 32): `GET /shop/:code/fulfilment`, `POST /shop/:code/cart` (`public` budget) and
  `POST /shop/:code/orders` (`checkout` budget, Turnstile when configured) name the shop by code only. The browser
  makes one random checkout key per visit; the order stores only its SHA-256 (unique), so the same key returns the
  same order instead of a second one. `GET /shop/:code/orders/:id?t=key` answers only when the key's digest matches
  that order (404 otherwise, on the `public` budget), so an order id alone never shows a name, phone or address.
  The `order.place` audit row masks `customerPhone` by key name. A signed-in session only links the account.
- Branch fulfilment (`GET`/`PUT /branches/:id/fulfilment`) needs `branch.read`/`branch.write`, keeps a scoped member
  to their own branches and answers 404 for another shop's branch.
- Product photos follow the asset rules: jpeg, png or webp up to 2 MB, a direct-upload grant for
  `product.write`, and the stored bytes checked against the registered size and SHA-256 before the product links
  them.

## The box: licence, egress and LAN TLS (Day 37)

- The licence's issuer key is a **build define**, never box configuration: an operator who controls the
  box's environment cannot swap it. Licence and confirmation files are signed, so editing them only locks
  the back office. Tills are never locked by licence state. Known limit: a box whose clock is wound back
  delays its ladder; the cloud confirms with its own clock.
- `POST /licence/confirmations` is public on purpose (tenant sweep `PUBLIC`): the Ed25519 signature by the
  licensed key is the credential, it covers the body and expires after 5 minutes, and the route is behind
  the public rate limit.
- On Bun the box's `fetch` refuses any internet host it does not use (`EgressRefusedError`, logged as
  `egress.refused`). Add one with `SHOPPER_EGRESS_ALLOW`, never by turning the guard off.
- The till pins the box's LAN CA on first use (one unverified download of `/ca.crt`, accepted only if it is
  a CA certificate); the enrolment code still proves the server. Cloud tills pin nothing.
- Backups leave the box only `age`-encrypted; the identity is Shopper's, not the box's.

## Secrets

- `SHOPPER_AUTH_SECRET` and `SHOPPER_LINK_SECRET` must be at least 32 bytes, or the runtime answers `503`
  rather than signing anything with a weak key.
- Cloud secrets are Worker secrets (`cf workers secrets update`); the box keeps them in its sealed config.
- `vp run guard` fails when a `.dev.vars` or `.env*` file is tracked (`.example` files hold placeholders). It
  also fails when a key named `…SECRET`, `…TOKEN`, `…PASSWORD` or `…_KEY` gets a written value in an app's
  deploy config. Test: `tooling/guard/secrets.test.ts`.

## The till's local database

- Every installed register opens SQLCipher with a 32-byte key. On Electron the key is sealed by
  `safeStorage` (DPAPI on Windows) next to the device token.
- A standalone host install without `databaseKey` refuses to start. Only `plaintext: true` opens a plain
  file, and that is for development and tests. Enrolment configs carry no key: Electron seals one after
  enrolment.
- Test: `till/storage/encryption.test.ts`. A wrong key or no key cannot read the file, and its header is not
  `SQLite format 3`.

## Tenant isolation

- There is no row-level security. Every query takes `orgId` from the principal, never from the request.
- `tests/integration/security/tenant/sweep.test.ts` is the proof:
  - It lists every route the API mounts from `createApi(...).routes`.
  - It calls each one as shop A's owner with each of shop B's ids in the path, the query and the body. The ids
    come from every table that has an `org_id`.
  - A response may never show another B id or B's sentinel name, and a `2xx` may never serve the B id it
    was given.
  - Nothing may answer with a `5xx`, except a `503` from a service the test runtime leaves off (`UNAVAILABLE`).
  - B's rows must hash the same before and after, and A's rows may not reference B.
  - A's cookie naming B must be refused everywhere except the public routes.
- **The sweep finds every new route by itself.** A new write whose input an id-only body cannot pass fails the
  sweep until it has an entry in `tests/support/security/bodies.ts`, or `till.ts` for a register upload.
  The entry must be a valid body with the other shop's id in every reference and a fresh id for what it creates.
  A route that is public on purpose goes in `PUBLIC`, with the reason in review.

## Personal data in the audit log

- The audit log is append-only and hash-chained, so what goes in cannot come out. `redact()` in
  `packages/audit/src/chain.ts` runs on every payload, `before` and `after`, on both Postgres and SQLite:
  - secrets (PIN, password, token, OTP, ID and card numbers) become `[REDACTED]`
  - phones, MSISDNs, WhatsApp and MoMo numbers, TINs and Ghana Card numbers keep only their last four:
    `••••••7654`
- Fields are matched by key name, so new commands are covered without opting in. Name a field for what it
  holds (`phone`, `tin`, `ghanaCard`) and it is masked.
- The record tables keep the full values.
- Logs carry `{ event, orgId, id, error }`, never request bodies, emails or phones.
- Test: `security/pii.test.ts`.

## Dependencies

- CI runs `vp pm audit --production --level high`.
- A high or critical advisory is fixed by bumping the direct dependency. When a parent holds the package
  back, add a pinned override in `pnpm-workspace.yaml`, set to the first patched release.

## Box release, setup and updates (Day 38)

- **Signed releases.** Shopper's Ed25519 release key signs a manifest of every file's SHA-256, the kind (`install`, `update`,
  `taxpack`), the version and the build date. Its public half is a build define, never box configuration, so an operator cannot
  swap it. The box checks it at every boot (folder, Rivet engine, its own binary) and before it stages an update; the installer
  checks it with `openssl` before it changes the machine. The installer carries its own copy of the public key: support compares
  the fingerprint it prints.
- **Setup code.** The installer prints a 12-character code once; only its SHA-256 is stored (`box.env`). `/install` compares in
  constant time, refuses after five wrong codes in 15 minutes (in memory: a restart forgives them; a box answers its own shop
  network), creates the shop under an advisory lock so two submissions make one, and answers 404 for ever once a shop exists.
- **Updates.** Bundles are copied to the box, never uploaded through the browser. A file name is a name, never a path. Refused:
  unsigned or forged, a file changed after signing (named), older or same version, built after the licence's `maintenanceUntil`,
  no genuine licence. A verified backup is mandatory. The box only writes `apply.json`; a root helper switches slots and
  restarts, and switches back if the new box is not healthy. The pre-update dump it keeps for a rollback is the shop's whole database in
  plain form: mode 600, owned by the box's user, deleted once the update is healthy or restored (Day 39). A tax rule pack's
  `taxrules.json` must match its signed manifest byte for byte, or nothing is applied (`tests/integration/box/taxpack.test.ts`).
  The till feed (`/till/updates/<channel>/<file>`) serves only named files from the running slot's `till/` folder; a path is
  refused (`tests/integration/till/updates.test.ts`).

### Docker box updates

The updater's Docker socket grants **root access on the host**. Only this container mounts it.
It has no network and runs no listener. Keep the Compose directory private: it controls the
commands run on the Docker daemon and contains the database and application credentials.
The box checks a bundle before requesting installation. The updater treats `apply.json` as
untrusted: it checks the file name, release signature, version, maintenance and signed digest
of a private copy of `image.tar` before `docker load`. It does not unpack arbitrary archive paths
as root. A verified backup precedes replacement. It restores the previous tag and runs the same
database rollback as the native installer if readiness or `doctor` fails.

## Data export (Day 41)

- **No credentials leave.** A Shopper Archive carries no password or PIN hash, sign-in session, session key, device
  credential or one-time code (`dump/tables.ts`, held by `coverage.test.ts` and by seeded secrets that the dump test
  greps for). People reset their password or PIN and registers enrol again after a move.
- **The signing key** (`archive_key`) lives in the database like `session_key`, so a restored box signs with the same
  key; it is never exported, never in an audit payload, and not shown (only a fingerprint). It proves an archive is
  unaltered, not who made it.
- **Who.** `export.run`, granted to the owner and admin roles, not till-allowed. Every route is in the tenant sweep; a
  job id from another org is 404 on get, download and delete.
- **Audit.** `export.entity`, `export.archive.start|seal|fail|delete|download` name the entity, counts, size and job
  (never rows or keys). An archive is a copy of everything the org owns: it is as sensitive as a database dump, so the
  screen says so and Delete removes the parts.

## Box → cloud move (Day 42)

- **Credentials cross only the licence-signed move.** The archive never carries them. On Move to cloud, the box sends
  password hashes, cashier PIN hashes and the session key in the commit body of a request signed with its licence key.
  The cloud applies them inside the import transaction, then nulls them in `archive_import`, whether the import
  succeeds or fails. They never reach a blob, a log or an audit payload, so people keep their passwords and PINs.
- **Who may import.** `/migration/imports*` is public to sessions (it is in the sweep's `PUBLIC` list) but needs a
  valid licence signature. The licence's `org` must be the archive's org (403), and an org that already exists in the
  cloud is refused (409). The signed message covers the full path the box called (`shopper-path`), so a host that
  strips `/api` still verifies, while a replay to another path does not.
- **Registers.** A `reloc/1` message is signed by the issuer key and checked by the till against
  `buildInfo.licenceIssuer` and its own device id. `/devices/relocate` redeems a hashed one-time code (single use,
  7 days), is rate-limited with enrolment, and issues a new token for the existing device. The box's old token does
  not work in the cloud.
- **The moved box** refuses every write with 423 except sign-in, the move screen and the register handshake.
  `migration.run` is the owner's, org-wide only (`requireOrgWide`).

## Cloud → box move (Day 43)

- **Who may claim.** `/migration/handover/*` is in the sweep's `PUBLIC` list but needs a licence signature. Only the
  licence the move issued (from the box's request code, `migration.onprem.licence`) is accepted (403), and only with
  the sealed archive's manifest hash (409). The claim's answer is the only place credentials cross.
- **The setup code guards the box.** `POST /install/import` checks the installer's code (wrong codes limited, as for
  `POST /install`) and that the licence is genuine for this machine and key, before anything is claimed.
- **Registers move only after verification.** The cloud keeps each `reloc/1` message until the box's report agrees.
  A till pins a LAN box's CA (trust on first use) before it spends its one-time code.
- **The leaving cloud org** refuses member writes and register pushes with 423 while the move is open, claimed or
  archived. Only the owner can call it off, and only before it is archived.

## Relay org (v1.5 Day 46)

- **Box identity.** `/relay/*` is in the sweep's `PUBLIC` list: every request carries a `signedRequest` by the box's
  licence key (401 when missing, forged, stale beyond 5 minutes or not matching its body). Each signature is
  single-use: `relay_nonce` keeps its SHA-256 for ten minutes, so a replay is refused 401.
- **Who may relay.** Only a licence platform staff enrolled (`relay_box`, `platform.tenant.update`), not revoked and
  with the Online Orders add-on (403), with `maintenanceUntil` today or later (402). The relay acts on `licence.org`,
  never on an org the request names. Enrolment refuses a licence Shopper did not sign (422) and an org that already
  trades in the cloud (409).
- **Nothing else writes a relay org.** Every member write gets 423 (`refuseRelayEdits`), and the `relay_lock` trigger
  on `tax_class`, `category`, `product`, `product_barcode` and `price` refuses any writer that has not set
  `shopper.relay` (SET LOCAL) to that org. Only `relay.publish` and relay provisioning set it. A publish batch is a
  strict field allowlist (`relayBatch`), and an id that is another org's row is never updated.
- Nonces and the heartbeat's `last_seen_at` are protocol state, not business data, and write no audit row; enrolment,
  the add-on switch, revocation and every publish batch do.
- **Data residency (Day 53).** The box portal's "What leaves your building" card is `RESIDENCY` (`core/relay/residency.ts`):
  every field of every body the box sends, in the owner's words. `tests/integration/relay/residency.test.ts` walks the
  strict schemas (`relayBatch`, `relayCustomers`, `relayOrderEvents`, `relayImageOffer`, `relayHeartbeatBody`) and
  fails on a field the page does not show or a field it shows that nothing sends: widen a schema and the page must
  say so. The heartbeat body is an allowlist too (`publishLagMs` only).
- **Purge (Day 53).** A relay org keeps a finished order (`completed`, `refunded`, `cancelled`, `expired`, every refund
  `processed`) for `org.relay_purge_days` (the box owner's choice, 1–365, default 30, published with the shop row).
  The daily watchdog's `purgeRelayOrders` then deletes it and every row naming it, on relay orgs only; the audit row
  (`relay.orders.purged`) holds the count and ids, no shopper data. Journal entries and the audit chain stay.
- **Add-on licence flag and billing (Day 53).** Switching Online Orders on (enrolment or `PATCH`) is refused 409 once
  `relay_box.maintenance_until` (the licence's, stored at enrolment) has passed. The add-on is billed through the
  normal billing workflow (GHS 400 × boxes with it on, not revoked; a month with none is raised `void`). A relay org
  has no owner to pay through a checkout, so staff collect it by hand and an unpaid invoice never refuses the box.
