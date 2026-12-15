# Deployment, versions and migrations

Nothing reaches staging or production unless CI is green: `vp check`, `vp run guard`,
`vp test --run`, `vp run build` and `vp run typecheck`.

## Environments

| Environment | Cloud                                                          | On-prem                                             |
| ----------- | -------------------------------------------------------------- | --------------------------------------------------- |
| Dev         | `vp run dev` (workerd locally), Neon dev or local PG18         | `vp -C apps/box run dev` against local PG18 + Rivet |
| Staging     | `shopper-edge-staging`, https://shopper-api-staging.temtem.dev | A staging box on the LAN                            |
| Production  | Workers + Neon (per `cloudflare.config.ts`)                    | Sealed Bun binary at the customer's site            |

Infrastructure identifiers live in each Worker's `cloudflare.config.ts` only (`apps/edge`,
`apps/portal`), evaluated per `--mode` (`staging`, anything else is dev). Plain configuration (bucket
names, the R2 S3 endpoint and region, the portal origin) is a `bindings.text()` value there. Credentials
are `bindings.secret()` declarations: the name is in the repo, the value never is. Set values with
`vp exec cf workers secrets update <NAME> --worker <worker> --text "$VALUE"` (from an environment
variable, never typed inline) or Workers Builds secrets for Workers, and the sealed
config for the box. A declared secret that is missing on the Worker fails the deploy (code 10057); verify
names with `vp exec cf workers secrets list --script-name <worker>`.

## Cloud release

`main` deploys to **staging only**, through Cloudflare Workers Builds (the dashboard git integration)
on `shopper-edge-staging`, `shopper-portal-staging`, `shopper-admin-staging` and `shopper-shop-staging` (the online
store, https://shopper-shop-staging.temtem.dev). Production goes through the `release` skill.
Workers Builds does not wait for GitHub CI, so merge to `main` only when CI is green.

Both Workers run from the repo root. Each app owns two scripts, invoked as `pnpm --filter <app> run
<script>`:

| Script           | Edge (`@shopper/edge`)                                                                                                                                              | Portal (`@shopper/portal`)                                |
| ---------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------- |
| `build:staging`  | `cf build --mode staging`                                                                                                                                           | `vp build --mode staging`; the build also prerenders the SPA shell |
| `deploy:staging` | `tooling/cloudflare/deploy.ts edge`: PG migrations (`DATABASE_URL`, fails fast), `cf d1 migrations apply <id>` then a pending check, `cf deploy --prebuilt`, smoke test | `deploy.ts portal`: `cf deploy --prebuilt`, smoke test    |

- `deploy:<stage>` builds first in the same run: any other `vp run` clears every app's `.cloudflare/output`.
- Both builds write `.cloudflare/output/v0` (gitignored): `config.json` (the build mode) and
  `workers/default/worker.config.json` with every binding, text value, secret declaration and domain.
  `deploy.ts` refuses to run unless that output is mode `staging` and a `*-staging` Worker. The portal
  uses `vp build` because `cf build` hands the framework build no `--mode`; the output is the same.
- D1 migrations run by database id, read from the build output (`cf d1 migrations apply <id> --dir
  packages/db/sqlite/migrations`); after applying, `deploy.ts` lists again and fails if anything is pending.
- `vp` and `cf` are repo devDependencies, so `pnpm run` finds them with no bootstrap step.
  The image's default pnpm is older than ours: set `PNPM_VERSION`. Set `CF_SEND_TELEMETRY=false` in CI.
- Worker secrets in the build environment are pushed with `cf deploy --secrets-file`: `deploy.ts` writes
  the declared secrets that are present in the environment to a private temporary file. Prefer setting them
  once (below); they persist across deploys.
- `tooling/cloudflare/smoke.ts <edge|portal|admin> <url>` checks edge `/health` (200 and `Shopper-Version`)
  and `/health/ready` (200 `ready`), and portal `/`, `/products` (SPA shell) and `/api/health` (JSON). `deploy.ts` runs it against the
  custom domain from the build output, retrying while it propagates.
- Production is a two-step release (see Production below): upload a version that serves nothing, then
  promote it. No percentage split: the Durable Objects and Workflows live in the edge, and two versions
  serving one store's sequencer or a running Workflow at once is not worth the risk for the pilot.
- `worker-configuration.d.ts` in `packages/adapters/cf` holds the workerd runtime types; there are no
  generated binding types to commit.
- Bump `compatibility_date` deliberately, in its own PR, with the Workers suite green.

### Workers Builds settings

Set under each Worker, **Settings > Build** (or `cf builds triggers create`). Connect `adzamkomladev/shopper` to all
four. `shopper-shop-staging` copies the admin column with `shop` for `admin`; a trigger needs the Worker to exist,
so its first deploy is `vp run deploy:staging` in `apps/shop`.

| Setting                      | `shopper-edge-staging`                                                                      | `shopper-portal-staging`                                                | `shopper-admin-staging`                                                |
| ---------------------------- | ------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------- | ---------------------------------------------------------------------- |
| Git branch (production)      | `main`                                                                                      | `main`                                                                  | `main`                                                                 |
| Non-production branch builds | Disabled (Branch control)                                                                   | Disabled                                                                | Disabled                                                               |
| Root directory               | `/`                                                                                         | `/`                                                                     | `/`                                                                    |
| Build command                | `pnpm --filter @shopper/edge run build:staging`                                             | `pnpm --filter @shopper/portal run build:staging`                       | `pnpm --filter @shopper/admin run build:staging`                       |
| Deploy command               | `pnpm --filter @shopper/edge run deploy:staging`                                            | `pnpm --filter @shopper/portal run deploy:staging`                      | `pnpm --filter @shopper/admin run deploy:staging`                      |
| Build watch paths            | `apps/edge/*`, `packages/*`, `tooling/database/*`, `tooling/cloudflare/*`, `pnpm-lock.yaml` | `apps/portal/*`, `packages/*`, `tooling/cloudflare/*`, `pnpm-lock.yaml` | `apps/admin/*`, `packages/*`, `tooling/cloudflare/*`, `pnpm-lock.yaml` |
| Build variables              | `NODE_VERSION=24.21.0`, `PNPM_VERSION=12.9.1`, `CF_SEND_TELEMETRY=false`                    | Same                                                                    | Same                                                                   |
| Build secrets                | `DATABASE_URL` (required); Worker secrets (optional)                                        | Worker secrets (optional)                                               | Worker secrets (optional)                                              |

- Watch paths keep docs-only changes (`docs/`, `tests/`, `.github/`) from redeploying. All three
  include `packages/*`, so a shared change triggers every one.
- `DATABASE_URL` is the Neon staging **direct, non-pooled** URL, because migrations take locks.
  Hyperdrive uses its own configured connection.
- Optional Worker secrets as build secrets: the `bindings.secret()` names in `cloudflare.config.ts`
  (`SHOPPER_AUTH_SECRET`, `SHOPPER_LINK_SECRET`, `PAYSTACK_SECRET_KEY`, `MAILEROO_API_KEY`,
  `MAILEROO_FROM`, `SHOPPER_S3_ACCESS_KEY_ID`, `SHOPPER_S3_SECRET_ACCESS_KEY`, plus
  `SHOPPER_AUTH_URL` on the edge only; the portal has it as text). `SHOPPER_BOOTSTRAP_TOKEN` is dev only.
- No `CLOUDFLARE_ENV` variable: the build mode comes from `--mode staging` in the scripts. Delete a
  leftover `CLOUDFLARE_ENV` or `SHOPPER_S3_BUCKET` build variable on every trigger.

### Order and rollback

- The portal and admin bind the edge's Durable Objects and Workflows (`script_name: shopper-edge-staging`), so
  **the edge must deploy first**, above all when a class or migration changes. If both trigger
  together and the portal fails on a missing class, retry the portal or admin build once the edge build is
  green.
- Roll back with `cf`: find the previous version with
  `vp exec cf workers deployments list --worker shopper-edge-staging` (or `-portal-` / `-admin-staging`), then
  send it all traffic with `vp exec cf workers deployments create --worker <worker> --strategy percentage
  --versions '[{"version_id":"<id>","percentage":100}]'`, or pick a version in the dashboard. Rollback does not revert PG or D1 migrations: they are
  forward-only, so keep them expand-compatible with the previous version.

### Production (Day 28)

Production is `shopper-{edge,portal,admin,shop}-production` on `shopper-api.temtem.dev`, `shopper.temtem.dev`,
`shopper-admin.temtem.dev` and `shopper-shop.temtem.dev`, with its own Neon branch, Hyperdrive, D1, three R2 buckets, queue and
dead-letter queue. It builds with `--mode prod`, never `production`: Vite's default build mode is already
`production`, and that must stay a dev build.

- `deploy:production` builds, then uploads a version (`cf workers versions create`, tagged
  `v<version>`) that serves nothing: the bindings and secrets resolve, traffic does not move. A Worker
  that was never deployed (Cloudflare error 10007) cannot take a version, so it is skipped here and the
  promote's `cf deploy` creates it; any other failure to check stops the release.
- `deploy:production -- --promote` migrates (edge: Neon over `DATABASE_URL`, then D1), runs `cf deploy`
  to all traffic and smoke tests, including `/health/ready`. Order: edge, portal, admin.
- `.github/workflows/release-cloud.yml` runs both (input `promote`) on the `cloud-production` environment,
  which holds `CLOUDFLARE_API_TOKEN` and the direct `DATABASE_URL`. Staging stays on Workers Builds.
- `deploy.ts` refuses a build for another stage and a production build whose D1 or Hyperdrive id is
  empty. The ids live in each `cloudflare.config.ts` under `ids.production`, filled at provisioning
  (`docs/pilot/cutover.md`).
- `GET /health/ready` (shared API, every host): 200 `{status:"ready",checks}` when the database answers,
  holds every migration the build expects (journal count against `buildInfo.schemaVersion`) and the cache
  answers; otherwise 503 naming the failed check, never the error. `no-store`, `Shopper-Version`.
- Uptime: `.github/workflows/uptime.yml` probes `/health/ready` and the two shells every 5 minutes once the
  repository variable `PRODUCTION_LIVE` is `true`. A failed run emails the watchers. No Sentry on Workers;
  Workers Logs and Traces are on.
- Backups: Neon point-in-time restore, history 7 days or more on the production branch. To prove a restore,
  branch at a timestamp and run `vp exec tsx tooling/backup/verify.ts <branch-direct-url>`: it checks the
  migrations and verifies every shop's audit streams, and exits 1 on any failure.
- Rollback: `docs/pilot/rollback.md`.

### One-time setup

1. Create the staging API token for Workers Builds (**My Profile > API Tokens**). The generated token
   has Account Settings read, Workers Scripts edit, Workers KV edit, Workers R2 Storage edit, Zone
   Workers Routes edit and User Details/Memberships read. Add **D1 edit** (migrations) and, if a deploy
   reports an authorization error, **Queues edit** and **Hyperdrive read**. Use the same token for all three
   Workers.
2. Connect the repo to all three Workers and enter the table above. Keep non-production builds off.
3. Add the build secret `DATABASE_URL` to the edge.
4. Set the Worker secrets once, for each Worker, unless pushed as build secrets (the secrets from
   `apps/edge/.dev.vars.example`): `vp exec cf workers secrets update <NAME> --worker shopper-edge-staging
   --text "$VALUE"` (or `shopper-portal-staging`, `shopper-admin-staging`). Bucket names, the S3 endpoint and region are config, not secrets.
5. Push a commit that touches the edge and check the build log: migrations, deploy, smoke.

### Toolchain pins and age-rule waiver

`cf` is `1.0.0-beta.17`, `@cloudflare/vite-plugin` is `2.0.0-beta.v.1` (apps/edge and apps/portal) and
`@cloudflare/vitest-plugin` is `1.4.4` (`tooling/worker/tests`), all exact. The two-week
package-age rule is waived for this beta toolchain; the waived packages and their transitive Cloudflare
deps are listed in `minimumReleaseAgeExclude` in `pnpm-workspace.yaml`. Wrangler is no longer used for
anything operational: secrets and rollback go through `cf`, and live logs are Workers Logs in the
dashboard. The root `wrangler` devDependency remains only for the sync snapshot test's `unstable_dev`. Re-checked 2026-10-31: `cf`
is still only published as betas (latest `1.0.0-beta.26`) and `@cloudflare/vite-plugin` 2.x is still
`beta`, so the waiver stands. Re-check after 2026-11-30: move to stable releases and drop the waiver
entries.

## Public site and release pricing

`apps/site` builds a static landing page with no Worker entrypoint. Deploy from that folder with
`vp run deploy:staging` or use the last step of Release cloud for production. The domains are
`shopper-site-staging.temtem.dev` and `shopper-site.temtem.dev`; signup and login point to the
matching portal. Preview the actual staged assets with `vp exec playwright test -c playwright.site.config.ts`
from the repo root. For staging Workers Builds, follow the admin commands with `site` in place of `admin`.

Both production release workflows run the billing price test with `SHOPPER_RELEASE=1` before any
deployment or signing. Set the one-time and support renewal prices in `packages/core/src/billing/price.ts`
before releasing; a zero placeholder blocks release.

## Box release

The box is one sealed Bun executable plus the pinned Rivet engine, installed from one offline file.

- **Seal** (`vp run box:seal [-- --portal <dir> --out <file>]`, `tooling/box/seal.ts`): `bun build --compile --bytecode` of
  the bundled `apps/box/src/main.ts` (no top-level await: bytecode cannot hold it). The database migrations, the portal's
  static files and the resvg/harfbuzz wasm are packed into one embedded `payload.bin` (`apps/box/src/pack.ts`); the Rivet
  napi addon is embedded too (`tooling/build/rivet.mjs` names it literally for Bun). Nothing is read from `node_modules` or the
  build tree at run time: `sealed.test.ts` runs the binary on a bare Ubuntu container to prove it.
- **Start**: verify the release (below), run pending migrations (forward only, one advisory lock), add a `shopper_meta`
  `upgrade` row per shop whose version changed, then serve. `shopper-box backup` and `shopper-box doctor` are subcommands.
- **Release signing**: `SHOPPER_RELEASE_SIGNING_KEY` (an Ed25519 private JWK, a CI secret) signs `manifest.json` (`rel/1`:
  kind, version, build date, schema version, SHA-256 of every file) with `tooling/release/sign.ts`. The public key is built in
  (`SHOPPER_RELEASE_KEY`, like the licence issuer). At boot the box refuses to start unless its folder, its Rivet engine
  and its own binary are what Shopper signed, and names the file. A build without the key (development) checks nothing.
- **Installer** (`vp run box:installer`, `tooling/installer/build.ts`): `shopper-box-installer.run`, a shell header with the
  release public key and a tar payload: the sealed box and engine (slot `a`), PostgreSQL 18, Caddy, Avahi, age and rclone as .deb
  files (apt downloads them once, at build time, after checking the PostgreSQL repository's pinned key fingerprint in
  `pins.json`), units and the Caddyfile. Shopper signs the hash list; the script verifies it with `openssl` before touching the
  machine. On Ubuntu 24.04 x86-64 as root, offline: `sudo sh shopper-box-installer.run`. It creates the `shopper` user, the
  database (role with `CREATEDB`, for the backup's scratch restore), `/etc/shopper/{box,engine}.env` (random secrets, mode 640),
  starts everything, checks https://shopper.local through Caddy's CA and runs `shopper-box doctor`, then prints a one-time
  **setup code**. The engine keeps its own state under `/var/lib/shopper/rivet` (the preview engine has no PostgreSQL store; the
  Notion row said "pointed at the same PG").
- **First boot** (`https://shopper.local/setup`, which sends a browser to `/install`): the setup code (its SHA-256 is
  `SHOPPER_SETUP_CODE_HASH` in `box.env`), the shop and first store, the owner, and the licence (paste `licence.json`; the
  request code is on the page). One audited transaction (`box.install`); afterwards `/install` answers 404. The installer sets
  `SHOPPER_SINGLE_SHOP=1`, so the only shop in the database is the tenant for every request.
- **Publishing**: run the `Release box` workflow (`release-box.yml`) from the release tag ("Use workflow from":
  `v1.5.2`), so the code that holds the key is the tagged code. Its `box-release` environment holds the secret
  `SHOPPER_RELEASE_SIGNING_KEY` and the variable `SHOPPER_LICENCE_ISSUER` (the licence issuer's public key); give the
  environment Required reviewers (the job waits for one before it starts) and restrict its deployment refs to `v*` tags. It refuses to run without both keys (a box built without the issuer's key
  enforces no licence) or when the tag is not `v` + `package.json`'s version, builds the portal, and
  `vp run box:installer -- --out <installer> --update <bundle> --docker <directory>` stages the native installer,
  update bundle, `shopper-box-image-<version>.tar`, `compose.yml`, `.env.example` and `init.sh`. The signed update
  contains the same Docker archive as `image.tar`. The image tag comes from the build, not a registry.
  The publish step uses the `box-release` environment's `CLOUDFLARE_ACCOUNT_ID` variable and
  `CLOUDFLARE_API_TOKEN` and `R2_PARENT_KEY_ID` secrets (the parent R2 token and its access key ID).
  It uses `cf` for temporary credentials scoped to the release tag and the runner's `aws s3 cp`
  for multipart transfer to R2 (the `cf` single PUT endpoint is limited to 300 MB).
  Create private `shopper-releases` (nonproduction: `shopper-releases-dev` and `shopper-releases-staging`),
  with public access off. Give the portal and edge S3 signing credentials read access to their stage's
  bucket. Set `SHOPPER_TILL_UPDATE_URL` to the public register feed for cloud builds.
  Both production workflows reject zero licence or renewal prices.
  Smoke-test those exact bytes on the staging box; never rebuild a published bundle,
  since its signed build date decides which licences may install it. Ship a new version instead.
  Known gap: the bundle carries no register feed (`till/<channel>/` in the slot, `apps/box/src/tillfeed.ts`) because no
  register release exists yet; registers on a box keep their version until the `Release box` run copies the stable feed in.
- **Updates**: a signed bundle (`tooling/installer/update.ts`: the slot folder as a .tgz, manifest kind `update`) is copied to
  `/var/lib/shopper/updates` (USB or scp). The owner opens Billing → Updates (`billing.manage`). The box refuses a bundle built
  after the licence's `maintenanceUntil` (tax rule packs always pass that check), one older than what runs, and one not signed
  by Shopper; then makes the verified Day 37 backup (refusing the update if backups are not set up: `/etc/shopper/backup.env`),
  unpacks into the spare A/B slot (`/opt/shopper/slots/{a,b}`, `current` is a symlink), checks every file and writes `apply.json`.
  `shopper-update.path` wakes `/opt/shopper/bin/shopper-apply` (root), which flips `current`, restarts the box, and flips back
  with a `rolled_back` result if it is not healthy in 90 s. **Install after closing** is the `box-update` Workflow (`sleepUntil`,
  one at a time).
- **Rollback with restore (Day 39)**: the update's verified backup is also kept on the box as
  `/var/lib/shopper/updates/pre-update.dump` (mode 600) with `pre-update.dump.json` (its migration count). A box that fails
  to start writes why to `boot-error.txt`. After switching back, `shopper-apply` runs `shopper-box rollback` from the old slot
  as the box's user: same migration count → the dump is dropped ("changed nothing"); more → the dump is restored into a fresh
  database that takes the shop's name, and the changed one is kept as `shopper_failed_<stamp>` for support (drop it once
  read). The result's message carries the reason and what was done; Billing → Updates shows it. A healthy update removes the dump.
- **Tax rule packs (Day 39)**: a bundle of kind `taxpack` holds `taxrules.json` (rules as the tax module takes them) signed
  in its manifest. Install applies it at once (`tax.pack.apply`, audited, no backup, no restart, never scheduled), whatever the
  licence's maintenance date: applying the same pack twice changes nothing, and a pack with any rule already in force is refused whole.
- **Restore runbook (spare box, Day 39)**: install the spare from the installer, stop `shopper-box`, then
  `age -d -i <identity> -o shopper.dump <last nightly>`, `dropdb shopper && createdb -O shopper shopper`,
  `pg_restore --no-owner -d $DATABASE_URL shopper.dump`, start the box at the old box's address (`shopper.local`, same LAN IP).
  Registers need nothing: at their next handshake the box says how many of their sales it holds, and a register whose
  acknowledged sales outnumber that queues them again (`till.sync.replay`); the box takes each once, with its receipt number.
  Refunds, shifts, stock counts and other uploads the backup missed are not replayed (shortcut, Day 39). A cashier
  sign-in newer than the backup is recorded again from its **session grant**: at sign-in the box HMAC-signs the
  session (register, branch, cashier, role, permissions, times, proof hash) with the org's `session_key`, a database
  row, so the dump carries it (`box.env` secrets are new on a spare). The register keeps the grant and sends it with
  the proof; a box without the session checks the signature and the proof, and records it once
  (`cashier.session.restore`, audited) while the cashier still holds that role, keeping only permissions the role still
  grants and ending at deactivation or a branch scope; an offline session under it is adopted after it. Accepted
  limits: a revocation, role change or new cashier made after the backup is lost with it (a cashier or role the dump
  lacks is refused and stays on the register), and anyone who can write the database can mint a grant, as they could
  already insert a session. A register's receipt blocks the backup missed are issued again, the same numbers (up to 10 000 ahead).
- Backups (Day 37): `shopper-backup.timer` runs nightly at 02:30 when `/etc/shopper/backup.env` exists. Each run is
  verified before upload (restore into a scratch database, identical row counts per table) and lands in R2
  as `shopper-<UTC stamp>.dump.age`. To restore: `age -d -i <identity> -o shopper.dump <file>`, then
  `pg_restore --no-owner -d <url> shopper.dump` and `tooling/backup/verify.ts <url>`. Shopper keeps the age
  identity; the box only has the recipient. Bucket lifecycle (retention) is R2 policy.
- Licence (Day 37): build the box with `SHOPPER_LICENCE_ISSUER` (the issuer's public key). The owner reads
  the request code on the box's Billing page; `SHOPPER_LICENCE_SIGNING_KEY=… vpx tooling/licence/issue.ts
  --request <code> --org <id> --site <name> --maintenance <yyyy-mm-dd> [--terminals 5]` prints
  `licence.json` for `SHOPPER_LICENCE_DIR`. An air-gapped site gets a `confirmation.json` the same way a
  check-in returns one. The edge holds the same key as the secret `SHOPPER_LICENCE_SIGNING_KEY`.
- **Air-gapped updates (Day 40)**: plugging a USB stick into the box starts `shopper-usb@<device>` (udev rule
  `/etc/udev/rules.d/99-shopper-usb.rules`). `/opt/shopper/bin/shopper-usb` mounts it `ro,nosuid,nodev,noexec`, copies
  only regular top-level files named like a bundle (`*.tgz`, at most 2 GB; links never followed) into
  `/var/lib/shopper/updates` as `shopper`, mode 640, and unmounts. It trusts nothing on the stick: the bundle is checked
  when the owner presses Install, as any other. `journalctl -u 'shopper-usb@*'` says how many bundles it copied.
- **Registers on the box LAN (Day 40)**: the one signed till installer serves both. On first run the register tries
  `https://shopper.local` for 3 s; a box that hands over its CA at `/ca.crt` is pinned and becomes its server, otherwise
  it uses the build's cloud upstream (`SHOPPER_TILL_UPSTREAM` at runtime overrides both, for development). The enrol
  screen names the server; when mDNS is blocked (a Windows network set to Public), **Change server** (Alt+S) takes the
  box's address (`192.168.1.20` or `shopper.local`), pins its CA and restarts the register on it. Only before enrolment.
  Caddy answers by address too: a TLS connection with no name gets an on-demand certificate for the address it reached,
  from the same internal CA (rate-limited to 5 a minute). Give the box a fixed or reserved LAN address: a register that
  enrolled by address follows that address.
  Trust on first use, as for the pin itself: a rogue `shopper.local` on the shop LAN could take an enrolment code.
- Not in the installer yet: RustFS (box imports need `SHOPPER_S3_*`; receipts and snapshots use local files), the OS egress
  firewall beyond inbound ufw rules, the Shopper Archive import step (Days 41–44).

## Till release (Day 27)

The register ships as a per-user NSIS installer (x64 only: `better-sqlite3-multiple-ciphers` has no win32-ia32
prebuild) and updates itself with electron-updater from an R2 feed.

- **Feed.** Bucket `shopper-till-releases` behind a custom domain, set as `SHOPPER_TILL_UPDATE_URL` at build time.
  Each channel is a folder, `pilot/` and `stable/`, each with `latest.yml`, the installer and its blockmap.
  `stable/Shopper-Setup-x64.exe` is the download alias the onboarding wizard links to (`SHOPPER_TILL_DOWNLOAD_URL`
  defaults to it). `latest.yml` and the alias are `no-cache`; versioned files are immutable.
- **Release.** Bump `package.json`, then run the `Release till` workflow (`.github/workflows/release-till.yml`,
  environment `till-release`). It builds a signed installer (`till:package -- --win nsis --x64 --channel pilot
  --sign`) and `till:release -- --channel pilot` uploads it, refusing a version already there and a `latest.yml`
  whose sha512 does not match. `latest.yml` goes last, so a till never sees a version whose files are missing.
- **Signing.** Azure Trusted Signing. Secrets `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`;
  variables `AZURE_TRUSTED_SIGNING_ENDPOINT`, `_ACCOUNT`, `_PROFILE`, `_PUBLISHER`. `--sign` without all seven fails
  and names the missing ones.
- **Private manual pilot.** For trusted pilot stores only, set `SHOPPER_MANUAL_PILOT_PUT` in `till-release`
  to a short-lived presigned PUT for a fresh private object (`application/octet-stream`). Check
  `SHOPPER_TILL_UPSTREAM`, then select `manual_pilot` in **Release till**. This produces an unsigned
  x64 installer with both cloud and Box updates disabled (`SHOPPER_TILL_MANUAL_ONLY=1`). Compare the
  downloaded file's SHA-256 with the run log, remove the PUT secret and share a private download with
  the store. Send the hash separately. Before installation, check `(Get-FileHash .\Shopper-Setup-<version>-x64.exe
  -Algorithm SHA256).Hash` in PowerShell. Windows may show an unknown publisher. Install the next
  signed build manually; never promote the unsigned file or put it on either update feed.
- **Staging tills.** Select `staging` in **Release till** for the manual staging build. Windows installs
  **Shopper Staging** alongside **Shopper**, with a separate shortcut and `%APPDATA%\Shopper Staging`
  register. Launch **Shopper Staging** and use the shop and enrolment codes from the staging portal.
  Keep the live register and its pending sales in place. The staging portal's `SHOPPER_TILL_DOWNLOAD_URL`
  is `https://shopper.releases.temtem.dev/staging/Shopper-Setup-x64.exe`.
- **Channels.** Each org has `update_channel` (`stable` by default). Platform staff with `platform.tenant.update`
  move an org on the admin Tenants list. The till hears its channel in the sync handshake and follows that feed.
- **Promotion.** Once the pilot shop has run a build, `vp run till:promote` copies pilot's current release to
  `stable/` and repoints the alias.
- **Minimum version.** `SHOPPER_MIN_TILL_VERSION` (edge and portal text binding, box environment) is sent in the
  handshake. A till below it finishes its open shift, then opens no new one until it updates (`UPDATE_REQUIRED`);
  with no shift open, main installs the update as soon as it is downloaded. Empty means no minimum.
- **Installs.** A downloaded update installs when the register next quits, never during a shift. Restart now on the
  Update required screen installs at once (needs `register.settings` and no open shift).
- **Rollback.** There is no downgrade: publish a higher patch with the fix (or the previous code) and promote it.
- **Crashes.** `SHOPPER_SENTRY_DSN` at build time turns on Sentry in the main process. Events are scrubbed with
  `redact()`, the register's secrets and Ghana phone numbers before they leave the till.

## Versions (never hard-code one)

- `package.json` owns the product version (SemVer). `tooling/build/info.ts` injects
  `SHOPPER_VERSION`, `GIT_SHA`, `BUILD_DATE`, `SCHEMA_VERSION`, `SYNC_PROTOCOL` and
  `ARCHIVE_FORMAT` into every build. Read these constants, never a string literal.
- Every API response carries `Shopper-Version`. Every audit row and sale is stamped with
  `app_version`.
- Bump a compatibility version only when its contract changes: schema, sync protocol, event `v`,
  archive format, tax rule pack, licence format.

## Database migrations

- Forward-only and idempotent. Generate with
  `vp exec drizzle-kit generate --config packages/db/pg/drizzle.config.ts`. Never edit an applied
  migration.
- Breaking changes use **expand → migrate → contract** across at least two releases. The server
  accepts only sync protocol 4 after the approved Day 11 and Day 14 till-data resets; older tills must re-bootstrap. `min_till_version` forces old tills to update.
- Every migration is exercised by `tests/integration/db` against a fresh PG18 database, rerun to
  prove idempotency.
- Synced events carry `v`. Changing an event's shape bumps `v` and adds an upcaster. Old events and
  archives are upcast, never rejected. `price.changed` v1 deliberately leaves out the price
  `reason`: it stays in the back office, and the payload lists its fields one by one.

## Release checklist

1. CI green on the release commit. Version bumped in `package.json`.
2. Migrations reviewed for expand/contract safety and lock duration on large tables.
3. Staging deployed, and the till sync, a full sale, and the Z-report verified against staging.
4. Gradual production rollout watched in Workers Logs/Traces. Rollback version noted.
5. Box binary built, signed and smoke-tested on a staging box before any site install.
6. Release notes written for owners: what changed, in plain language.
7. After merge, tag the merge commit `v<version>` and publish `docs/releases/<version>.md` as its GitHub release.

The `release` skill walks through this list.

## Auth link and email configuration

The edge requires `AUTH_FLOWS` bound to the exported `AuthWorkflow` class, and `KYC_FLOWS` to `KycWorkflow` (workflow `shopper-kyc-<stage>`; it needs the Arkesel secrets and the link secret, otherwise the KYC case routes answer 503). Set a dedicated
`SHOPPER_LINK_SECRET` of at least 32 characters alongside `SHOPPER_AUTH_SECRET` and
`SHOPPER_AUTH_URL`; do not reuse the authentication secret. Set `MAILEROO_API_KEY` and
`MAILEROO_FROM` to a sender on a domain verified in Maileroo. The sender is trusted runtime
configuration, never request input. `MAILEROO_ENDPOINT` is optional for the local network
integration fake; production defaults to `https://smtp.maileroo.com/api/v2/emails`.
`SHOPPER_AUTH_URL` also supplies the trusted origin and setup-link base URL.
`SHOPPER_SHOP_URL` (optional, edge and box) is the online shop's origin. The text asking for an order review links to
`<SHOPPER_SHOP_URL>/<code>/orders/<id>?r=<token>`, a token signed with `SHOPPER_LINK_SECRET` that opens that order and
takes one review until the review window closes. Without it the text asks with no link.

Use Worker secrets for these values and sealed box configuration on-prem. No sender configuration
makes delivery fail visibly in its checkpoint and leaves explicit retry available. Every box closes public onboarding and keeps the controlled bootstrap-token path;
only the edge explicitly enables `publicOnboarding` in the shared runtime.
The box's current memory workflow engine cannot recover waiting timers on restart; PostgreSQL
still rejects expired/consumed links. Automatic engine recovery is the day 36 slice.

Provisioning reads compiled metadata in shipped callers and explicit build metadata in tooling.
`SCHEMA_VERSION` is derived from the final migration-journal index, so CLI and shipped install
records agree without requiring injected globals in raw TypeScript tooling.

## Direct asset uploads

Apply the asset-table migration before deploying the upload API/browser together. The catalogue import endpoint now accepts JSON `{ assetId }`, while `/catalogue/imports/uploads` issues grants; multipart clients must migrate. Sync envelopes, audit hashes and public auth/tax URLs retain their existing contracts.

The dev/staging private imports buckets are `shopper-imports-dev` and `shopper-imports-staging`, bound as `IMPORTS`; existing `shopper-assets-dev`/`shopper-assets-staging` remain bound as `BLOBS` for snapshots. Cloud internal operations use these native bindings. Provision a private imports bucket independently of the existing generated-snapshot R2 binding. Set `SHOPPER_S3_ACCESS_KEY_ID` and `SHOPPER_S3_SECRET_ACCESS_KEY` as Worker secrets; the endpoint, bucket and region are text bindings in `cloudflare.config.ts` (sealed box configuration holds all five on-prem). R2 uses its S3 API endpoint and region `auto`; RustFS uses the browser-reachable S3 endpoint and configured region. Use a separate Object Read & Write token scoped to each imports bucket; these credentials sign grants only on the cloud. Internal R2 reads/writes/deletes require no S3 credentials. Bind credentials to the imports bucket and required operations. Never expose credentials in browser or log signed URLs.

Receipt PDFs use a second private bucket, bound as `RECEIPTS` in `apps/edge` and `apps/portal` (`shopper-receipts-dev` for dev with `dev: { remote: true }`, like `IMPORTS`, and `shopper-receipts-staging` for staging). `SHOPPER_S3_BUCKET`, `SHOPPER_S3_RECEIPTS_BUCKET`, `SHOPPER_S3_ENDPOINT` and `SHOPPER_S3_REGION` are text bindings in `cloudflare.config.ts` (the endpoint is `https://<account id>.r2.cloudflarestorage.com`, the region `auto`); only the access key pair stays a secret. The box reads the same names from its sealed config; its RustFS bucket is `shopper-receipts-dev`, created by `vp run storage:setup`. Owner action before receipts upload on staging: create the `shopper-receipts-dev` and `shopper-receipts-staging` buckets and an Object Read & Write token scoped to them (or extend the imports token). Until then grants answer 503 and tills keep their PDFs and retry.

The new `register.settings` permission (till Register settings, test print, drawer test) is seeded only for orgs created after Day 12. For an existing org, an admin grants it to the owner and manager roles on the portal Roles screen, or the environment's data is reset.

Configure CORS for exact portal/local origins with PUT and Content-Type. Use HTTPS for non-loopback endpoints and keep the bucket private. Validate provider storage quotas and retention for abandoned uploads separately from the application's bounded processing limit. No production storage policy is changed by the development setup script.

Local tests require `vp run services:up` then `vp run storage:setup`; the latter targets only loopback RustFS with fixture credentials. No dev database reset is required for this cleanup; migrations are forward-only. External R2 deployment, real hardware and the future production box embedding are separate release verification.

Portal = TanStack Start in SPA mode: a prerendered static shell served by Workers Static Assets; one Worker runs only for `/api/*` (the shared Hono API through native Hyperdrive, D1, R2, Durable Object and Workflow bindings) and `/_serverFn/*` (host-only server functions). Backoffice data stays on the shared API so the box SPA and Electron reuse it. The staging portal is hosted at `https://shopper-staging.temtem.dev` with its own Hyperdrive, D1, R2, queue, Durable Object and Workflow bindings (the Durable Objects and Workflows live in `shopper-edge-staging`); there is no `API` service binding. Workers Builds runs `deploy:staging` per Worker (see Cloud release); the build output (`.cloudflare/output/v0`) carries every binding, text value, domain and `runWorkerFirst` rule. Set staging `SHOPPER_AUTH_URL` to the portal origin, and permit that exact origin in imports-bucket PUT/Content-Type CORS. Local dev imports CORS permits `http://localhost:5173` and `http://127.0.0.1:5173`; no wildcard or public bucket access is needed.

## Inventory and low-stock SMS (Day 16)

Apply `0024_inventory` (portal stock records, unit cost, reorder points, alerts, stock takes and
branch alert phones). Dev data is disposable: reset it rather than backfill. Create the queues
`shopper-notifications-<stage>` and `shopper-notifications-dlq-<stage>` before deploying the edge
Worker, whose `queue()` export is the consumer. Set `ARKESEL_API_KEY` as a secret on both Workers
(`cf secret`); `ARKESEL_SENDER` is a text binding (`Shopper`) and must be an Arkesel-approved sender
ID of at most 11 characters. Without the key the hosts enqueue nothing and no SMS is sent; the box
reads the same names from its sealed config. Supplier writes now need `stock.write` instead of
`product.write`.

## Customers, credit and loyalty (Day 17)

Apply `0025_customers`: customers, holds, the two append-only ledgers (with reject-history triggers), tiers,
statement links and deliveries, tier notices, KYC cases, the org settings columns, `sale.customer_id`, hold-linked
tenders, and the 36 permission codes (`customer.read`, `customer.write`, `customer.manage`, `kyc.approve`),
backfilled to existing orgs by role.

**Versions.** Sale event v5, change feed and snapshot v4, receipt v3, refund v2 and shift Z v2 ship together, with
v3/v4/v2 upcasters on the server. A till on the old build keeps pushing v4 sales, which upcast, but cannot read a v4
feed: update tills with the release.

**Reset dev data and till databases.** Dev data is disposable: run `vp run db:reset`, `db:migrate` and `db:seed`,
and delete each till's SQLite database (SQLite step 9 to 11 add `customer_lookup`, `customer_upload`,
`account_payment` and rebuild the draft tender table). Do not backfill.

**Workflows.** Create `shopper-kyc-<stage>`, `shopper-account-<stage>` and `shopper-statements-<stage>` with the
edge Worker (`apps/edge/cloudflare.config.ts`) and bind them as `KYC_FLOWS`, `ACCOUNT_FLOWS` and `STATEMENT_FLOWS`.
Workflows need no manual setup beyond the deploy.

**Secrets.** None new. Statement links and the KYC OTP use the existing link secret (at least 32 characters);
Arkesel and Maileroo keys are the ones already configured. Without Arkesel the KYC routes answer 503.

**Public route.** `/statement/*` is public on the portal: it is in the prerendered shell, and the API serves
`GET /public/statements/:token` (and `/pdf`) with no session, rate limited per client, answering 503 when the
link secret is missing.


## Tax (Day 18)

Apply `0026_tax`: the org's `tin`, `vat_registered_from` and `price_mode`, the `vat_return` table, the refund's
`credit_note_number` (unique per org) and the `org-setting` feed entity. Orgs that exist when it runs stay
registered (a one-shot column default). The new `tax.return` permission is seeded with the roles; the accountant
holds it.

**Versions.** Sale event v6, refund v3, change feed and snapshot v5 and receipt v4 ship together, with upcasters on
the server. A till on the old build cannot read a v5 feed: let every till upload its outbox, then update the tills
with the release and reset their databases.

**Reset dev data and till databases.** Run `vp run db:reset`, `db:migrate` and `db:seed`, and delete each till's
SQLite database. Do not backfill. Each shop's owner enters the TIN in Tax → Settings before receipts print it.

## GRA E-VAT fiscalisation (Day 19)

Apply `0027_fiscal`: `fiscal_doc`, `fiscal_archive`, `asset.verified_sha256` and the `fiscal-doc` feed entity. The edge
Worker gains the `FiscalLane` Durable Object (`FISCAL_LANE`, SQLite storage) and `FiscalArchiveWorkflow`
(`FISCAL_ARCHIVE`, `shopper-fiscal-archive-<stage>`).

**SDC.** `SHOPPER_SDC_URL` and `SHOPPER_SDC_KEY` are not declared yet: until GRA grants sandbox access no lane runs
and documents wait as pending (the dashboard says so). When access is granted, declare both on edge (URL as text, key
as a secret), set the secret on every staging Worker before pushing, and point the box's environment at the same
pair.

**Retention.** Add an R2 lifecycle rule on the assets bucket that keeps objects under `fiscal/` for six years and
never deletes them earlier. RustFS on a box keeps them until the nightly mirror has them in R2.

**Versions.** Receipt v5 and change feed and snapshot v6 ship together. Let every till upload, update the tills,
then reset dev data and the till databases (`vp run db:reset`, `db:migrate`, `db:seed`). Do not backfill documents
for old sales.

## Browser Run (receipt rendering)

`apps/edge` and `apps/portal` bind `BROWSER` (`bindings.browser({})`; compatibility date 2026-03-24 or later). Browser Run is available on every Workers account and needs nothing enabled in the dashboard. `quickAction` does not run in local dev; no local code path calls it yet, so the binding has no `dev: { remote: true }`. Add that (it requires a Cloudflare login) when a route starts rendering online-order PDFs. Tests use `tooling/browser/server.ts`, a Playwright Chromium stand-in (CI installs Chromium before `vp test --run`).

## Payments, billing and approvals (Day 23)

Box sales (Day 55) require migrations 0056–0061, `SHOPPER_LICENCE_SIGNING_KEY` (set this secret
on the portal and edge, and on admin for support moves; its public key must match the one embedded
in the installer), Paystack and
the `RENEWAL` binding (`RenewalWorkflow` on edge, bound through edge on portal). The existing
watchdog starts a run for each issued term. Its key is `renewal-<licenceId>-<maintenanceUntil>`
because the shared workflow port disallows colons. Reminders use the notification queue and Maileroo.
Set the public till alias with `SHOPPER_TILL_DOWNLOAD_URL` at build time.

Owners move an issued licence under Downloads & licence. For another move within 30 days, a
platform operator with `platform.tenant.update` can send the new box’s `{ "request": "…" }` to
`POST /platform/licences/:licenceId/moves`. The owner downloads the replacement in the portal.
The old licence loses relay access and receives HTTP 410 on check-in; the existing offline
grace and read-only deadlines still apply.

Apply `0031_payments`: the provider column and fee on `payment`, the webhook dedupe ledger `payment_event`,
`payment_refund`, `settlement` and `settlement_line`, `approval_request`, `subscription` and `invoice`,
`org.momo_provider` and the `receipt_email` dedupe table, plus the `payment.reconcile` and `billing.manage`
permissions. It was edited before its first release, so reset dev databases rather than migrate them forward.

Cloudflare: create the Workflows `shopper-momo-refund-<stage>`, `shopper-settlement-<stage>`,
`shopper-approval-<stage>` and `shopper-billing-<stage>` (bindings `MOMO_REFUND`, `SETTLEMENT`, `APPROVAL`,
`BILLING`). They are defined on the edge Worker; the portal Worker binds the same four through `worker: edge`.
Hubtel is optional. `HUBTEL_CLIENT_ID`, `HUBTEL_CLIENT_SECRET` and `HUBTEL_MERCHANT_ACCOUNT` are declared as secrets
only in dev, because a declared secret blocks a deploy until it is set. To turn Hubtel on, set them with `cf secret put`
on the edge, portal and admin Workers. Build env vars do not reach them, since `deploy.ts` pushes declared secrets only.
Without them Hubtel cannot be picked in Payments → Settings and every org stays on Paystack. Hubtel calls back to
`${SHOPPER_AUTH_URL}/api/webhooks/hubtel`. MoMo refunds start only when `PAYSTACK_SECRET_KEY` is set.

Box: it reads the same Hubtel names from its sealed config, runs refunds, settlements and approvals on its memory
engine, and has no subscription, so it is never read-only. Billing is cloud only.

## Onboarding, KYB and the admin app (Day 25)

- Migration `0033_onboarding` is additive (onboarding, kyb_case, kyb_director, kyb_document, the new permissions).
- The edge Worker binds `ONBOARDING_FLOWS` and `KYB_FLOWS`; KYB also needs `PAYSTACK_SECRET_KEY` for the bank list
  and subaccounts.
- The admin Worker deploys like the portal (`apps/admin`, staging and production environments) and sets
  `SHOPPER_PLATFORM_ORG` to the platform org's code. Seed that org with its owner before the first sign-in.
- `SHOPPER_TILL_DOWNLOAD_URL` is read at build time for the wizard's installer link. Unset, the Till step says the
  installer is coming soon and still issues enrolment codes. Day 27 defaults it to the stable feed's alias.
- KYB documents live in the receipts bucket under `receipts/kyb/`.

## Data export on a box (Day 41)

A box makes its own archives: the same workflow on Rivet, parts in the box's blobs (RustFS or disk), and no internet
needed (`tests/integration/box/drills/export.test.ts` runs it on the sealed binary with the WAN refused). The owner
downloads the file in the browser to a disk or a USB stick; a box-side write to a stick is not built. Migration
`0043_exports.sql` adds `export_job`, `archive_key` and the `export.run` permission (the owner and every role that can
manage roles get it). On a restart the box starts again any archive still marked running. Behind Caddy a streamed
download may arrive without `Content-Length`; the file is complete either way. The cloud needs the `ARCHIVE_EXPORT`
workflow binding (declared in the edge and portal configs) and the `RECEIPTS` bucket on the workflow's Worker so
uploaded files can be read.
