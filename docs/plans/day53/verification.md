# Day 53 — verification record

Notion row "v1.5 · 8 · Data residency & ops". Plan: [plan.md](plan.md).

## Tasks → where they are proved

| Task                                                             | Code                                                                                                                                 | Tests                                                                                               |
| ---------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------ | --------------------------------------------------------------------------------------------------- |
| "What leaves your building": exact fields                        | `core/relay/residency.ts` (`RESIDENCY`, `NEVER_PUBLISHED`), `GET /settings/online` on a box, backoffice `settings/online/residency`  | `relay/residency.test.ts` (schema walk both ways; box answer), e2e `portal/settings/online.spec.ts` |
| … per-category switches                                          | existing category switches on the same page (Day 47)                                                                                 | `catalogue/online.test.ts`, e2e `portal/settings/online.spec.ts`                                    |
| … purge period                                                   | `org.relay_purge_days`, `PUT /settings/online { purgeDays }`, shop row `purgeDays` → relay org                                       | `relay/residency.test.ts` (1–365, audited), `relay/purge.test.ts` (travels with the publish)        |
| Purge job for completed orders                                   | `core/relay/purge.ts` (`purgeRelayOrders`, `relay.orders.purged`), `workflows/watchdog.ts`, `adapters/cf/watchdog.ts`                | `relay/purge.test.ts` (what goes, what stays, refund owed, relay orgs only via the watchdog)        |
| Relay health dashboard: last heartbeat, publish lag, inbox depth | heartbeat `publishLagMs`, `relay_box.last_published_at`, `core/relay/health.ts`, `GET /platform/relays`, admin `/relays`             | `relay/health.test.ts`, `relay/enrol.test.ts` (staff only), e2e `admin/relays.spec.ts`              |
| Licence flag + billing for the GHS 400/month add-on              | `relay_box.maintenance_until`, `relay/commands.ts` (support check, subscription), `billing/charge.ts`, `relayAccess` 402 when unpaid | `relay/billing.test.ts`, `relay/auth.test.ts`                                                       |

## Each new test seen failing

- `purge.test.ts`: failed before `purgeRelayOrders` existed; with the "refund still owed" guard removed, test 1 fails.
- `residency.test.ts`: failed before the disclosure and the box answer existed; with `sku` taken off the page, the
  walk reports `products.sku`.
- `health.test.ts`, `billing.test.ts`: failed before the code (no lag stored; enrolment with support ended answered
  201; no subscription; 200 instead of 402).
