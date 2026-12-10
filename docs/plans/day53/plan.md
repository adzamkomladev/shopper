# Day 53 — v1.5 · 8 · Data residency & ops

## Context

Notion row "v1.5 · 8 · Data residency & ops" (Box, Portal, Security, P0). Tasks:

- "What leaves your building" page in the box portal: exact fields, per-category switches, purge period
- Purge job for completed orders in the relay
- Relay health dashboard (your side): last heartbeat, publish lag, inbox depth per site
- Licence flag + billing for the GHS 400/month add-on

**Done when:** an owner can see and control exactly what is in the cloud.

The v1.5 proposal adds: "The cloud purges completed orders after a configurable period (default 30 days) once the box
has acknowledged them", "boxes without active maintenance cannot enable the add-on", and the add-on is "GHS 400 /
month per site, ex-VAT".

Working rules (user, memory): no subagents; tests first; one commit per slice; push once at the end; PR, watch CI
until green (fix and push if red), merge; update Notion (Day 52 is already Done with remarks; Day 53 gets its own).
Data is disposable. Review: Codex `gpt-6.2-sol` (agent files, skills, `.codex/` and `ai-workflow.md` already say so
and already describe the ship loop; nothing to change there). Branch `day53-residency-ops` from `main` at `6da61273`
(PR #73 merged).

## What exists (traced)

| Task                | Today                                                                                                                                                                                                                   |
| ------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Residency page      | `/settings/online` (backoffice `screens/settings/online`): on a box the Online Orders switch + buffer; everywhere the per-category switches. Nothing says what is published                                             |
| Exact fields        | The allowlist is the strict Valibot schemas `relayBatch` and `relayCustomers` (`core/schemas/relay.ts`); `tests/support/relay/allowlist.ts` checks every key of a whole run                                             |
| Purge period        | None. `org` has no purge setting; the relay keeps every order forever                                                                                                                                                   |
| Purge job           | None. The one daily watchdog (`core/workflows/watchdog.ts`, cron on Workers, timer on the box) only starts workflows                                                                                                    |
| Health: heartbeat   | `relay_box.last_seen_at`, set by `/relay/heartbeat`, which the Publisher sends only after everything due is on the relay                                                                                                |
| Health: publish lag | Not measured                                                                                                                                                                                                            |
| Health: inbox depth | `relayInbox` lists paid orders with `relay_acked_at` null; not counted anywhere staff can see                                                                                                                           |
| Health: staff page  | Platform app has Verification and Shops; no relay page. API has `POST/PATCH /platform/relays…` (enrol, switch, revoke), no list                                                                                         |
| Licence flag        | `relay_box.online_orders` (staff switch, Day 46); `relayAccess` refuses it off (403) and expired support (402). Switching it on ignores support                                                                         |
| Billing             | Cloud orgs: `subscription` (made at signup) → watchdog starts `runBilling` → `issueInvoice` priced by `invoiceAmount` (stores × registers) → dunning → `read_only`. A relay org has no subscription and is never billed |

## Decisions

1. **One owner setting, published like the rest.** `org.relay_purge_days` (int, default 30, 1–365) on both sides. The
   box owner sets it on `/settings/online` (`PUT { onlineOrders, purgeDays }`, audited by the existing
   `settings.online` command). The box publishes it in its `shop` row (`purgeDays`, optional: a pre-Day 53 box sends
   none and its relay keeps 30); the relay stores it on its own org row. A changed period re-publishes because the
   shop row's hash changes.
2. **The purge deletes, it does not redact.** On a relay org an order in a final state (`completed`, `refunded`,
   `cancelled`, `expired`) whose `updated_at` is older than the period is deleted with every row that points at it
   (events, lines, picks, adjustments, holds, payments, refunds, reviews, report lines, stock movements). The box holds
   the permanent sale record and fiscalises; the relay never does (Day 51), so no fiscal document is touched — a test
   proves a relay order leaves none. Journal entries have no foreign key to orders and stay (the ledger stays
   balanced). The audit chain is append-only and stays (its payloads are already masked). "Acknowledged by the box":
   a completed order is one the box reported; a refunded/cancelled/expired one the box never took or already
   answered, so a final status is the acknowledgement. One audited command `relay.orders.purged` per org (count and
   ids, no personal data).
3. **The watchdog runs the purge.** It is housekeeping on a clock, not a business process that waits: the daily
   watchdog calls `purgeRelayOrders` for every relay org (none on a box). No new cron, no workflow.
4. **The disclosure is the allowlist.** `core/relay/residency.ts` exports `RESIDENCY`: groups (shop tax profile,
   stores and branches, pickup and delivery, catalogue, prices, availability, opted-in customers, order updates, box
   health) each listing its wire fields with an owner-readable label, plus `NEVER_PUBLISHED`. A test walks the strict
   schemas of every request body the box sends and fails if any field is not disclosed or anything disclosed is not
   sent. `GET /settings/online` on a box returns it with `purgeDays`.
5. **Publish lag is the box's own measurement.** The heartbeat body carries `publishLagMs`: how long the run that ends
   in this beat took from start to everything-on-the-relay (box clock both ends, so no skew). The relay stores it on
   `relay_box.publish_lag_ms`; `/relay/publish` stamps `relay_box.last_published_at`. Inbox depth = paid orders not
   yet taken (`relay_acked_at` null) and the oldest one's age. `GET /platform/relays` (staff, `platform.tenant.read`)
   lists every enrolled box with site, add-on, support end, revoked, last heartbeat, publish lag, last publish, inbox
   depth, oldest waiting, and billing state.
6. **The licence flag honours support.** `relay_box.maintenance_until` is stored at enrolment (re-enrolling a renewed
   licence updates it). Switching Online Orders on — at enrolment or with `PATCH` — is refused (409) once support has
   ended; switching off is always allowed.
7. **The add-on bills through the existing billing workflow.** Switching the add-on on gives the relay org a
   subscription (once; billing day = today capped at 28, first invoice a month later, as a cloud signup).
   `issueInvoice` on a relay org prices GHS 400 × its boxes with the add-on on and not revoked (`stores` = that count,
   `terminals` = 0); a period with none is raised `void` and the workflow ends without dunning. Unpaid at 14 days the
   subscription turns `read_only` as today, and `relayAccess` then refuses the box 402 "The Online Orders invoice is
   unpaid…", which the box's settings page already shows. Paying (existing webhook) restores it.
   `shortcut: the invoice email and checkout go to the relay org's owners; a relay org has none until the box owner
   is invited to it, so staff collect by hand until then — add the invoice to /relay/status for the box page if
   owners ask.`

## Behaviours as tests (written first, each seen failing)

`tests/integration/relay/purge.test.ts` (new; `inboxWorld`):

1. **A completed relay order older than the period is purged with everything that points at it**; one still in
   progress, one completed inside the period and another org's order are untouched; the audit row names the count.
2. **The box's purge period travels with its publish** (`PUT /settings/online { purgeDays: 7 }` on the box → next run
   → relay org `relay_purge_days = 7`), and the purge uses it; a batch with no `purgeDays` leaves 30.
3. **The watchdog purges relay orgs only** (a full org's old completed order stays).

`tests/integration/relay/residency.test.ts` (new):

4. **Every field the box can send is disclosed, and nothing else** (walks `relayBatch`, `relayCustomers`, the events,
   image and heartbeat bodies against `RESIDENCY`).
5. **`GET /settings/online` on a box lists what leaves and the purge period; a period outside 1–365 is refused 400.**

`tests/integration/relay/health.test.ts` (new; `relayCloud` / `inboxWorld`):

6. **A heartbeat records the box's publish lag; a publish records when.**
7. **`GET /platform/relays` shows each site's heartbeat, lag, last publish and inbox depth (count + oldest)**; a shop
   member is refused 403.

`tests/integration/relay/billing.test.ts` (new):

8. **Switching Online Orders on with support ended is refused; switching off is not.**
9. **The add-on starts a subscription and its invoice is GHS 400 per site with the add-on on**; none on → `void`.
10. **An unpaid add-on invoice does not turn the box away** (changed in review: a relay org has no owner to pay a checkout).

Existing tests to update: `tests/support/relay/allowlist.ts` (`/relay/heartbeat` now sends `publishLagMs`;
`/relay/publish` shop row `purgeDays`); `relay/enrol.test.ts` if enrol's returned row is compared whole; tenant
sweep entry for `GET /platform/relays` (staff route); admin e2e for the nav (a third link).

E2E:

- `tests/e2e/portal/settings/online.spec.ts`: on a box (replayed answer) the "What leaves your building" card lists
  the groups, the never-published list, and the purge period saves from the keyboard.
- `tests/e2e/admin/relays.spec.ts` (new, replayed `/platform/relays`): the table, empty state, the add-on switch.

## Changes

- **`@shopper/db-pg`**: `org.relay_purge_days`; `relay_box.maintenance_until`, `publish_lag_ms`,
  `last_published_at`; migration `0054_relay_residency.sql` (forward-only, idempotent).
- **`@shopper/core`**: `relay/residency.ts` (disclosure), `relay/purge.ts` (`purgeRelayOrders`), `relay/health.ts`
  (`relayHealth` list), `relay/commands.ts` (support check, subscription on switch-on), `relay/box.ts` (402 when
  read-only; heartbeat lag), `relay/settings.ts` + `schemas/relay.ts` (`purgeDays`), `relay/projection.ts` +
  `relay/publish.ts` (shop row `purgeDays`), `relay/publisher.ts` (lag in the beat), `billing/commands.ts` (relay
  pricing, void at zero), `billing/price.ts` (`RELAY_ADDON`), `workflows/watchdog.ts` (purge).
- **`@shopper/api`**: `routes/relay.ts` (stamp last publish), `routes/platform.ts` (`GET /platform/relays`),
  `routes/settings.ts` (residency in the box answer).
- **`@shopper/backoffice`**: `components/settings/online/residency.tsx` (card + purge form), schema/query additions.
- **`@shopper/platform`**: `screens/relays/screen.tsx`, `components/relays/{table,states}.tsx`, route, nav link (R),
  query + mutation for the add-on switch.

## UI

- **Box, `/settings/online`**: a third card, "What leaves your building", only on a box. Lead: "Only what is listed
  here is sent to Shopper's cloud, and only while Online Orders is on." A definition list per group (group name, then
  its fields as plain words). Then "Never sent" with the never-published list. Then the purge form: "Delete finished
  online orders from the cloud after" [n] days (1–365), Save (Mod+Enter), shared `SaveBar`. The category switches
  above remain the per-category control.
- **Platform, `/relays`**: heading "Relays" + count; `DataTable` (Site + licence short id, Status badge
  Live/Silent/Off/Revoked, Last heartbeat, Publish lag, Waiting orders (count, oldest), Support until, Billing,
  Online Orders switch). Phone keeps Site, Status, Waiting; tablet adds heartbeat; laptop adds the rest. Empty state
  "No boxes enrolled yet". Nav link "Relays" (R).
- Figma: the supplied frames are form fields (12:66), the till register layouts (27:2031, 45:852, 227:4900 Web Flow)
  and components (173:3087); none is a settings disclosure or an admin table. Follow the Components page tokens and
  the existing settings and Shops screens.
- `/ui-verify` with playwright-cli at desktop, laptop, tablet, mobile, till; keyboard; console; overflow.

## Rules at risk

- **Audit:** purge, settings and add-on switch are `defineCommand`s; heartbeat lag and last-publish stamps are
  liveness (no audit, as the heartbeat today).
- **Money:** `RELAY_ADDON = fromDecimal("400")` times a count through `mulQty`; no floats.
- **Cron:** none added; the watchdog is the one daily job.
- **Security:** `GET /platform/relays` is staff-only and in the tenant sweep; the purge only ever touches relay orgs.
- **Size:** `publisher.ts` 242 lines — the lag change must stay inside 250; `platform.ts` route grows, keep < 250.

## Slices (commit after each)

- **S1 Purge.** Migration, `purgeDays` through settings → projection → publish, `purgeRelayOrders`, watchdog; tests 1–3.
- **S2 Residency.** `RESIDENCY`, settings answer; tests 4–5.
- **S3 Health.** Lag, last publish, `GET /platform/relays`; tests 6–7.
- **S4 Licence flag and billing.** Tests 8–10.
- **S5 Box page.** Residency card + purge form; e2e; `/ui-verify`.
- **S6 Relays dashboard.** Platform screen; e2e; `/ui-verify`.
- **S7 Docs, review, ship.** `platforms.md` relay section, `security.md` residency, owner guide, `verification.md`;
  `vp check`, `vp run guard`, `vp test --run`; `/pre-merge-review` (Codex `gpt-6.2-sol`); push, PR, CI green, merge;
  Notion Day 53 ticked with remarks.
