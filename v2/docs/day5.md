# Day 5 · Release rehearsal

**Release blocked.** Keep the current deployment in service. No production signing, customer cutover
or feature freeze has been recorded. The [Day 4 workbook](day4/migration.xlsx) maps 91 screens across
73 management, 11 checkout and 7 platform entries. Its 80 mapped and 11 lab-only rows still need
candidate evidence. The [field checks](day4/local.md#what-remains-outside-the-local-lab) include
physical devices, live providers, fiscal submission and transfers between deployed systems.

## Rehearse a build

Use a clean checkout and record `git rev-parse HEAD`, the target OS and the CI run alongside each
result. Follow [test setup](../README.md#test) for PostgreSQL 18, the three web builds and the
Release test runner. Use disposable databases and no merchant credentials. From `v2/`, run the
[hosted build](../deploy/hosted/README.md#build), then run

```bash
SHOPPER_HOSTED_PUBLISH="$PWD/out" dotnet run -c Release --no-build --project tests -- \
  -class '*PublishedServicesTests' -failSkips
```

Lotus starts first and creates the schema. Poppy, Violet, Iris, Dahlia and Aster then start together
on loopback with the same database. The test checks the two sign-in pages, server-rendered marketplace,
API response for a missing shop, rejection of an anonymous live connection and worker health.
[Hosted configuration](../deploy/hosted/README.md#configure-and-start) covers the separate TLS and routing checks.

For the Linux box, publish Rose with its web assets and run the offline installer in a temporary directory.

```bash
dotnet publish src/apps/rose -c Release -r linux-x64 -o out/box
tests/deploy/package.sh out/box
```

The test generates a disposable signing key, rejects an unrelated key, installs twice and checks that
a changed archive leaves the active release intact. It starts the installed executable and exercises
the single-process shop through a forced restart. Release signing keys stay outside this rehearsal.

The packaged systemd unit stores the licence under `/var/lib/shopper/licence`. Before updating an
existing installation, check the service's effective `SHOPPER_LICENCE_DIR`. Preserve the existing
licence and box key. If the box already uses a different persistent directory, keep that absolute path
in `/etc/shopper/box.env`. Use the same directory for [activation](day4/local.md#activating-an-installed-box)
and service startup. Verify licence status before reopening the shop.

## Checkout handoff

The [Day 1 review](day1.md#interface-review) records three rounds and the receipt rounding decision.
The browser checkout now lives in Iris. Run [the demo-shop tests](day4/verification.md#browser-tests-against-demo-shops)
against a disposable shop. In particular, `checkout.spec.ts` covers customer lookup on an empty
basket, recall, money input, paused payments, delayed refund quotes, focus, rescanning, stale card
references, cash instructions and duplicate MoMo deposits. `PaymentRecoveryTests` checks that a
confirmed wallet payment above the revised price can be detached and reused only once.

## Acceptance checklist

Use the [fixture guide](day4/verification.md) for conditional runs. Record a pass, failure or blocker
for each gate on the same candidate. The test paths below are relative to `v2/tests/`. The final
column lists evidence still required before release.

| Gate | Test entry points | Evidence needed on the candidate |
| --- | --- | --- |
| T01 | `apps/lily/PublishedTillTests.cs`, `apps/rose/OneProcessTests.cs` | Start the signed Windows till and Linux box on clean machines. |
| T02 | `lib/domain/GoldenDayTests.cs`, `lib/application/TradingDayTests.cs` | Reconcile the golden day’s journals, sales, taxes and stock. |
| T03 | `lib/application/AuthorityTests.cs`, `apps/iris/ApprovalScopeTests.cs` | Repeat the role, branch and tenant checks on both deployments. |
| T04 | `apps/lily/PublishedUpgrade.cs` | Convert a real encrypted Windows profile twice and recover from an interrupted conversion. |
| T05 | `apps/lily/PowerLossTests.cs` | Force exits around the local commit and verify a single upload. |
| T06 | `apps/lily/ManagementOfflineTests.cs`, `apps/lily/StockQueueTests.cs` | Check allowed offline actions and prove refused actions leave no mutations. |
| T07 | `apps/lily/ReplayTests.cs`, `apps/violet/HubTests.cs` | Recover from an expired cursor and verify a single tenant-scoped subscription. |
| T08 | `lib/application/ReceiptAllocationTests.cs`, `lib/application/FiscalLaneTests.cs` | Race two devices for receipts, stock, fiscal submission and refunds. |
| T09 | `apps/rose/SettlementTests.cs`, `lib/jobs/WorkflowOwnershipTests.cs` | Interrupt timers, approvals and retries and verify a single owner resumes. |
| T10 | `apps/rose/InterruptedPaymentTests.cs`, `lib/application/PaymentRecoveryTests.cs` | Reconcile accepted charges, retries and refunds with the provider. |
| T11 | `lib/domain/PrintedBytesTests.cs`, `apps/rose/ArchiveReceiptTests.cs` | Verify private grants, PDF identity and paper output on both storage configurations. |
| T12 | `apps/rose/MoveFenceTests.cs`, `apps/rose/RelocationTests.cs` | Move a shop and its tills together in each direction and verify the old writer is fenced. |
| T13 | `apps/rose/ShopRestartTests.cs` | Roll back with later sales present and reconcile pending work. |
| T14 | `apps/lily/WholeShiftTests.cs` | Complete a keyboard-only shift on Windows with actual devices. |
| T15 | `apps/lily/SerialDeviceTests.cs`, `apps/lily/WindowsPrinterTests.cs` | Disconnect and recover the scale, scanner, drawer, display and printer. Inspect the paper and cut. |
| T16 | `apps/iris/browser/lan.spec.ts` | Disconnect WAN and LAN independently and recover the original checkout reference. |
| T17 | `apps/iris/browser/management.spec.ts`, `apps/lily/PriceWindowTests.cs` | Edit prices and permissions in both directions on a representative catalogue. |
| T18 | `apps/lily/InstallTests.cs`, `deploy/package.sh` | Exercise offline setup, licence, trust and recovery on signed Windows and Linux packages. |
| T19 | `apps/lily/OlderTillTests.cs`, `lib/contracts/CompatibilityTests.cs` | Trade with the supported prior client and its encrypted queue. |
| T20 | `hosted/HostedBrowserTests.cs`, `hosted/PublishedServicesTests.cs` | Exercise signup, payment, guest statements, orders and operator review through deployed origins. |
| T21 | `apps/rose/OneProcessTests.cs` | Verify all roles on the installed box and deployed image behind the proxy. |
| T22 | `apps/rose/ShopRestartTests.cs` | Recover after a forced restart with active browser, offline till, hub and workflow traffic. |
| T23 | `apps/rose/ShopLoadTests.cs` | Measure receipt and sync latency, memory and database sessions on the agreed shop machine. |
