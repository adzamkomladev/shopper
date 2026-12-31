# Day 1 evidence

28 December 2026. Linux x64, NativeAOT, Runwick 0.4.1 from NuGet. "Published" means the files a shop installs.

| Test | Claim | Result | Where |
| --- | --- | --- | --- |
| T01 | Published apps start with no developer tools | **Pass on Linux.** The till ran with an empty environment, no child process and no listening port. An earlier Windows Server CI run published and started the till | `PublishedTillTests`, `v2.yml` |
| T02 | The same trading day gives identical records | **Pass.** v1's golden day matches sale by sale: tax, receipt, content hash, postings | `GoldenDayTests` |
| T03 | Nobody does what their role does not allow | **Pass** | `AuthorityTests`, `DoorTests` |
| T04 | A v1 till opens in v2 as the same till | **Pass on a profile made by v1's code.** Twice gives the same result, and a failed takeover leaves v1 usable. Not tried on a profile from a real shop | `OlderTillTests` |
| T05 | An offline cash sale survives a forced exit | **Pass, published.** `kill -9` after the sale, then one sale, one stock movement and one balanced entry | `PublishedTillTests`, `PowerLossTests` |
| T21 | One process serves pages, API, SignalR, a Runwick job and a workflow that resumes | **Pass, published.** The box was killed while a scheduled price waited. The price began on time, once | `OneProcessTests` |

To check that the tests can fail, three rules were broken in a copy: the card amount, a tax and the repeat check. 29 tests
in four suites failed.

## Added after the first slice

| Now in v2 | Proof |
| --- | --- |
| Customers, credit accounts, account payments, points, monthly interest, lapsing points | `CustomerAccountTests`, `AccountWorkflowTests`, `TillAccountTests`, `LocalCustomerTests` |
| Mobile money through Paystack, in the browser and on the till | `MomoTests`, `MomoBoxTests`, `PaystackWebhookTests`, `TillMomoTests` against a stand-in for Paystack |
| Part payments, hold and resume | `CounterTests`, `TillBasketTests`, `CounterWindowTests` |
| Returns, here and from another till, with a manager's PIN where the shop asks for one | `RefundTests`, `RefundMoneyTests`, `TillReturnTests`, `TillReturnServerTests`, `ReturnWindowTests` |
| Receipts, credit notes, account slips and drawer commands for Epson and Xprinter over the network, Windows printer and serial connections | `PrintedBytesTests` match v1's bytes, `TillPrintingTests`, `WindowsPrinterTests` |
| Replaying an accepted or unanswered refund after restoring a backup | `RestoredBoxTests` checks the provider receives one request |
| Lost payment responses, changed prices and delayed receipts | `AccountRecoveryTests`, `PaymentRecoveryTests`, `SalesWindowTests`, `WalletWindowTests` |
| Browser keyboard shortcuts, quote failures, clearing payments, duplicate deposits and revisiting receipts | `tests/apps/aster/browser/checkout.spec.ts` in Chromium |

## Not verified

- No physical receipt printer, cash drawer, scanner or scale was connected. The bytes match v1's. The Windows printer and
  serial paths ran under Wine only.
- The Windows CI step has not run for this revision. No one tested a shop computer.
- Browser checks used the local demo shop. Staging sign-in remains unverified.
- No payment or refund went through a live Paystack account.
- Upgrading a running v2 box is untested.

## Not built yet

| Missing | What happens instead |
| --- | --- |
| Selling for up to eight hours after a session expires with no network | The cashier must reach the box to sign in. A sale v1 made in such a session is refused, and stays on the till |
| Asking a manager somewhere else to approve a discount or a return | The manager types their PIN. What v1 already had approved still uploads |
| Hubtel | Paystack only |
| Stored receipt PDFs | The browser can print the receipt. The till sends printer commands directly |
| Closing a shift, X and Z reports | v1 |
| Statements, tier notices by SMS, merging customers | v1 |
| Waking every account when a v1 database moves over | An account's interest and lapsing points start again with its next entry, or when loyalty settings change |

## Where v2 differs from v1 on purpose

1. v1 checks only `x-paystack-signature`. Deleting the old secret key stops verified webhooks in v1.
   v2 accepts both headers when their respective secrets are configured.
2. On a second partial refund, v1 can refuse a valid rounding difference over 5 pesewas. MoMo part refunds could also add up to
   more than was paid. v2 rounds the running total.
3. v1 could take expired points back twice.
4. v1 forgets unanswered returns on restart. v2 keeps each return and retries it with the original ID.
5. Both checkouts reject a second account payment with the same MoMo transaction ID.
6. For weighed goods, v1 could not request 34.608 from a wallet. v2 asks for 34.61, and the books keep 34.608.
7. When granting a credit limit, the approver records that they saw the Ghana Card. v1 files photographs too.

## Recovery limits

- After a restore, a MoMo sale whose payment record is missing stays visible on its till. The box refuses the sale as in v1.
- The till detects a restore when the box holds fewer of its sales than it previously acknowledged. The till then marks
  accepted and unanswered refunds for replay. If the restored box has no record of one of those wallet refunds, it flags
  the payout for manual review. A restore between sales can leave the count unchanged and escape detection.
- The till saves a pending MoMo account payment before sending it. After a timeout or gateway error, wait for
  sync and check the account before taking any more money.
- If the box does not answer a refund request, resume the same return before handing over money. If a restored
  box is still missing the sale, let the original till sync first.
- A saved credit note confirms the return. Check the provider for wallet delivery. The till and browser do not yet show live
  payout status. A card terminal is separate too. Keep its slip and reuse the reference if recording the refund fails.
- A corrected quantity or payout method clears the manager PIN and card reference. Whole items can only come back in whole
  units, except for the exact remainder of a historical part return. Weighed goods keep their thousandths.

## Defects the evidence found

1. Goods sold by weight could not be paid by card: 34.608 was owed and the terminal took 34.61. Both checkouts now settle the
   figure they show. The books keep 34.608, as v1 does.
2. A till could not join a box over HTTPS. Caddy signs through an intermediate certificate, which the pinning ignored.
3. One press of F5 finished a sale on the till. It now goes to the money first.
4. The box failed to start on a computer out of file watchers. It no longer watches its settings.
5. Someone limited to another branch could open a selling session in a browser. The sale itself was already refused.

## Interface review

Three independent design reviews scored the browser and native till together on ten Nielsen heuristics. Scores were
**24/40**, **29/40** and **31/40**. Round three used 27 fresh captures and source inspection. Its score predates the
last fixes. There was no fourth score.

The final pass covered repeat scans, hold and recall, adding a customer, cash and MoMo split payments, a phone code,
returns, payment history, settings and dark mode. Chromium showed no console errors or warnings during the walkthrough.
Checkout, sales, customer history, MoMo account payments, returns and invalid quantities fit at 1920×1080,
1440×900, 1366×768, 1024×700, 768×1024 and 390×844 without horizontal overflow.
The native window supports 1024×700 and up. The cash field, quick amounts and printer test controls fit at the minimum.
Some payment history and long receipts require scrolling. Forcing the native window down to 390 px clips the header and basket.

The receipt tax lines can differ from their displayed sum by a pesewa. We kept the stored tax and v1 printer bytes
unchanged for compatibility (round two, F29).

## Final checks

On Linux, 236 of 238 tests passed. The two Windows printer tests were skipped. All nine tests run against the published
Linux files passed, including seven repeats from the suite and two additional tests for the installed till.
All seven Chromium tests passed. The web build, both NativeAOT publishes and the Docker build succeeded.

## Measurements

| | Box | Till |
| --- | --- | --- |
| Linux x64 native file, bytes | 40,698,560 | 18,115,560 |
| Container image, bytes | 81,316,508 | |
| Memory after start, first slice only | 68 MB | 197 MB, drawing in software |

The first clean box publish took 89 s. The first slice was committed at 16:34 and the published tests passed at 18:09.
Human, build, review and rework time were not recorded separately.
