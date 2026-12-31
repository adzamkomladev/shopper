# Day 4 · Managing a shop

**837/837 automated cases passed** across Linux and Windows, with zero failures and zero unresolved skips.
See the [verification results and remaining checks](#verification-boundary) before planning a shop installation.

The [migration workbook](day4/migration.xlsx) covers all 91 earlier screens. **Mapped** names the current route or service owner.
**Lab only** means a device, live provider, signed installer or deployed service still needs qualification.
See [standalone setup, verification, export and the 19 follow-up entries](day4/local.md).

## Getting in and getting back to a sale

On the till, choose **Manage the shop instead** from setup or sign-in. Enter the server address, email and password.
The server must be reachable and trusted. An office user can start work without enrolling a register or opening a
drawer. A cashier already on a till can open an allowed workspace and return to the same basket. In a browser,
sign in and open **Management** (`/manage`). Ctrl+1 opens management where it is available.

The server supplies the sections, actions, choices and current record version to both clients. It resolves the user,
shop and permitted branches again when saving. Register activity uses its assigned branch. A shop-wide task requires
shop-wide authority. If your rights change, have the manager check access before retrying. Changing workspace
cannot add rights.

- Search first, then open the action on the matching row. If someone saved a newer version, load their changes and
  compare them with your draft. Check the conflicting fields before confirming.
- If the connection breaks after sending, use the retry on the same form. The request ID and contents protect the
  first result from being applied twice. Closing the form and starting a fresh operation loses that protection.
- Office changes require a connection. During an outage, use the till's existing offline sales, eligible local
  returns and stock documents. Keep the encrypted profile and unsent work on that machine.

## Where the work moved

| Staff task | Where to do it | What to check |
| --- | --- | --- |
| Add one product, edit a barcode or change a price | Catalogue, Scale labels and Suppliers | A shop price applies where there is no branch override. Check the branch and effective date. If a scheduled price begins while editing, refresh and check the new price before saving. |
| Update many SKUs | Catalogue → Import products | Check the proposed changes before confirming the batch. See below. |
| Receive goods, correct a quantity or count one item | Stock and Stock records | The item, location, quantity and last cost are together. Open the till stock workspace for an offline document. |
| Count a branch or category together | Stocktakes and Count sheets | Start one sheet for the branch. Count on the shop network, review every line and post once. |
| Investigate missing goods, slow sellers or stock value | Stock movements, Dead stock and Stock valuation | Search for the SKU or branch. Movements include sales and returns. The filtered total covers all pages. |
| Maintain a customer, review credit, terms or points | Customers, Credit ageing, Customer settings and Loyalty tiers | Check the verified limit, ageing and statement schedule. Till account entries remain with the customer. |
| Pick an order and give it to the customer or courier | Orders | Accept it, start picking and check every quantity. Record shortages and replacements before marking ready. Dispatch deliveries, then confirm handover. Use Reviews for flagged comments. |
| Follow up a charge or confirm a Hubtel transfer | Order payments | Match the order, location, original payment and refund first. Only record a completed transfer with its own Hubtel receipt. |
| Give someone access or retire a till | Staff, Invitations, Roles and Registers | Inspect branch limits before assigning a role. Cancel a pending invitation if it went to the wrong address. A used or cancelled link cannot admit another person. |
| Configure the shop | Settings, Branches, Online orders and Payment provider | Add a branch from its store. Use Branches for alerts, pickup, delivery fees, capacity and lead time. Online orders on the box controls the publishing buffer. |
| Request a credit limit or staff role and check the person's identity | Customers or Staff → Identity checks | Start at the person's record. Check their phone, identity and deadline before deciding. Existing v1 waits stay with their original service. |
| Check business verification progress | Business verification | Submit documents, save a multi-director draft or follow a review on the configured service. |
| Resolve an unpaid invoice or renew maintenance | Billing | Use the original reference. Check a pending payment before initiating another. A read-only subscription still permits billing recovery and trading. |
| Close or investigate a trading day | Reports, Product sales, Journal and Financial statements | Use the same date and location. Product sales counts till and online units before returns and shows returned units separately. Monetary totals come from journal postings. |
| Review the books, fiscal documents or tax | Finance, Tax, VAT returns and Fiscal documents | Review the period before locking it. A new dated rule leaves previous sale lines intact. A VAT return is a working record, with no external filing. |
| Investigate who did what | Audit and Audit integrity | Find the recorded actor, action and target. Use **Verify all** to check the entire shop history and each uploaded till history against their anchors. |

### Importing products

Import up to 100 products per batch. Choose an XLSX workbook (first sheet, up to 1 MiB) or CSV file
in the browser. On the till enter the full XLSX path or paste CSV or tab-separated rows. Include headings
and use values instead of formulas. The minimum example for a new product is below.

```csv
SKU,Name,Selling Price,Tax Class
TEA-50,Tea 50 bags,12.50,standard
```

Choose **Check rows**. Resolve the row indicated by an error and check again. Review the counts to create, update
and leave unchanged. Choose **Import products** to commit. A conflicting edit invalidates the preview. Check the
batch again after reviewing the current catalogue. New products default to Each and require a configured tax class.
Optional columns include Unit, Department, Category, Supplier, Online, Barcodes, Pack Barcode and Pack Qty.
Keep leading zeroes by using text cells for codes. Blank optional fields preserve existing values. Existing
units, tax classes, pack sizes and branch prices stay intact. The audit records a digest and counts without copying
the spreadsheet into the audit chain.

### Counting across a branch

Start a **Stocktake** for all active products or one category. In **Count sheets**, search by branch or SKU.
Each count records who checked the shelf and when. If the shelf is empty, record zero. Uncounted lines appear
first. A recount replaces the earlier count and its time. No goods or money move until the sheet is posted.

Sync the tills and check the number of counted lines before posting. For each product, the adjustment is the count
minus the quantity on hand at the time of that line. A later sale stays deducted. An incomplete sheet or a newer
count stops the whole posting. Refresh and recount before posting again. Cancelling leaves quantities unchanged.
Use **Stock movements** to trace the result and **Stock valuation** to check value by branch. V1 values positive
stock at the last received unit cost. Negative stock and missing costs are flagged and valued at zero. Archived
products with stock remain visible.

In **Dead stock**, choose the last trading day to include and a period of 30, 60 or 90 days. The report lists
active products with a positive balance and no sale at that branch during that period, including products that
have never sold. The most valuable stock comes first. The quantity, last sale and latest receipt cost are all
measured at the close of the selected day. A missing cost counts as zero.

### Late receipts and recovered counts

Keep v1's additive receipt rule. Receiving 2.500 after a count of 4.000 leaves 6.500, even when the goods arrived
before the count. Check whether staff already counted the goods. Record a reasoned correction if necessary.
Do not quietly discard the receipt.

A fresh count with any superseded line is refused as a whole. A previously accepted count being recovered follows
a different rule. Apply the lines with no newer count, flag skipped products for review, and post only the change
actually accepted. If every line is skipped there is no value posting. In **Stock records**, check the flagged SKUs
against their newer counts before taking any corrective action.

### Sending monthly statements

In **Customer settings**, set the statement day, minimum balance and channels. The schedule covers the previous
calendar month. A credit entry in that month can qualify a customer even when their balance is now zero.
An email needs a registered address and includes the statement PDF. Both channels use private links that expire
after 30 days. Revoke a shared link from the customer's **Statements** page. Revocation cannot recall a PDF.

Delivery needs the public shop address, link key and the chosen providers described in the [Day 3 guide](day3.md).
Queued means the statement has been prepared. Sent means the provider accepted it. If delivery fails, verify the
address or phone and the provider record before sending a replacement. A lost SMS acknowledgement can leave its
outcome uncertain.

### Correcting duplicate customers

In **Customers**, open the record to retire. Choose **Merge into another customer** and enter the exact name and
phone of the active customer who will keep the account. If several other records match, check and correct the
details before trying again. Resolve any open payment on the duplicate first. Check
both identities before confirming. The duplicate's debt and points move to the retained account as paired transfers,
leaving shop totals unchanged. The duplicate is retired and pending identity checks on it expire. A merge cannot
be undone with **Bring back**. To hide a customer temporarily, choose **Archive customer** instead.

An unpaid interest charge stays separate from principal, so it cannot earn more interest. If a till missed a
payment confirmation before the merge, retry that same payment. The original entry remains on the original
account and the reply identifies the retained customer. A sale completed during a hold's hour can still arrive
after a merge released the expired hold. The retained customer receives the charge or points debit. A hold
cancelled by a cashier cannot pay for that sale. Migration `0022_merge_holds.sql` starts recording the distinction.
If a split payment has expired, the till asks the server to reserve it again before completing the sale.
If the reservation has been released, remove that payment and take another. The basket and remaining tenders
stay open. The optional confirmation time in the hold response keeps a renewed sale within its reservation
when the till clock lags behind the server. Older clients may ignore this field.
Reconcile older released holds with the original till before taking further payment.
If a customer pays an outstanding balance while a duplicate account is being merged, check the retained
account before taking another payment. The displayed pesewa amount settles the exact balance there.

### Choosing loyalty rates

Use **Customer settings** to set the base rate, point value and expiry. In **Loyalty tiers**, add or edit the
minimum spend and earning rate for each tier. Enter spend in cedis and the rate in basis points. A rate of 250
earns 2.5%. The next sale uses the highest threshold the customer reached in the preceding 365 days,
including spend from all accounts merged into this one, even across successive merges. Archive a
tier to stop using it for future sales. Earlier points and the rates on past sales stay intact.

### Starting and reviewing an identity check

In **Customer settings**, choose whether identity documents are required and which types the shop accepts.
The choices apply to cases still waiting for a document. Choose at least one type if a document is required.
Use **Start credit check** on a customer with the correct phone number, or **Start role check** on a colleague.
Enter the requested limit or role. The shop needs a configured SMS sender and link secret. Carry the v1 secret
forward to preserve matches with previously verified documents. Use **Identity checks** to continue an open
case. Customer managers handle credit checks and role managers handle staff checks. Each needs shop-wide access.

Check the latest six-digit code with the person. A code lasts ten minutes and permits five attempts. A new
code replaces the previous one. Repeating a request after losing its reply counts as one attempt. A corrected
code is a new attempt. There are three sends per case, including the first. If delivery fails, confirm
the phone number and request a new code. A case that expires needs a fresh start. Record the full name and
document number from an accepted ID. The server keeps a masked number and keyed fingerprint. If the shop permits
skipping the document, choose **Send for review without ID**. The next step is due within seven days.

For a decision, open **Identity checks** with shop-wide approval access. Search by name or the last four digits of the phone.
Check the account and requested amount or role. If the ID matches another person, resolve the discrepancy first.
Confirm sighting only after checking the original document. Enter the approved amount in cedis or select an
allowed role. Record a short reason without personal numbers. A rejection leaves the previous limit or role intact.
If the deadline has passed, start a new check from the person's record. A case owned by the earlier service stays there.

### Checking the audit history

Use the date and search fields to inspect a particular event. **Verify all** also reads events outside this view,
starting at the first entry in every stored stream. It checks sequence, links, contents and recorded anchors in
one database snapshot. On failure retain the original records and note the stream and entry shown. Reconcile
offline tills separately. A server check only sees what has reached it.

### Picking and cancelling a paid order

After **Start picking**, compare each shelf item with the ordered quantity. Use **Record or correct a pick** to
record the quantity of the original product found, including zero. For an agreed replacement, include its SKU
and quantity. Check the revised list before choosing **Confirm picks and mark ready**. That confirmation records
all other items in full. An entirely empty order must be cancelled. The final check updates stock, credits the
missing goods and charges the replacement within the original allowance. Review any refund due before handover.

In **Orders**, check the order number, location and goods. Choose **Decline and refund** before acceptance or
**Cancel and refund** after acceptance. Confirm once. The stock and accounting reversal, fiscal credit and refund
request belong to the same order. Check the refund status separately. A queued request or an amount still due in
Hubtel does not confirm that the customer received money. Check with the original provider before retrying.
In **Order payments**, match the branch and order number to the original payment. Outstanding charges and
provider-managed refunds are for investigation. Use **Record completed refund** for a confirmed Hubtel payment
with a manual refund due. The action records a transfer already made. Record each Hubtel receipt against one
refund only, even when two payments belong to the same buyer. Two refunds can share the same order, amount
and original payment. Match the reason and refund record ID before recording the provider receipt.
An outstanding cancellation or fulfilment timeout still needs attention after an earlier shortage refund clears.
For goods sold by weight, the credit note keeps the exact value and tax. Subtract the revised bill rounded to
whole pesewas from the amount actually paid to see the provider refund. The journal records the rounding difference.
If the revised bill rounds to zero, change the picks or cancel the order for a full refund.
If the amount paid remains correct, there is no refund request. The pickup message uses the amount due.
Use the original service for relay orders and for an order that is already waiting there.

### Preserving a sale made before an edit

The server keeps prior VAT registration dates, seller TINs, scale formats and product codes. A sale queued before one of
these changes is checked against the inputs in force when it was made. This history starts with migration
`0021_sale_references.sql`. The receipt and fiscal invoice use the same seller TIN. The history cannot recreate
edits from before that migration. Sync tills before a change and
check that every till has received the new settings before relying on them.

### The trading day and legacy billing

The store-day workflow saves a comparison for the Accra day. The journal side includes redemptions in gross sales
before returns. The Z side sums shifts closed that day. A sale outside a covering closed shift puts the register
on the missing list, including sales after an earlier Z. Compare those IDs and the difference in **Reports**.
Check unsent work and shifts that crossed midnight before correcting a discrepancy. The summary is an audited
snapshot. A later receipt upload can change a live report.

Keep a pending v1 invoice or maintenance purchase and its provider reference through cutover. Signed success events
are matched to the stored reference, currency and amount. Repeated delivery cannot apply the payment again.
A mismatched or inconclusive verification stays pending. A provider failure is shown to the operator. Inspect
payment status in **Billing** before collecting again. A renewed licence follows the original purchase relationship.
An instance already owned by v1 stays there. Do not start a second worker for the same business key.

Run recurring subscription billing only on the hosted service. The configured `SHOPPER_PUBLIC_ORIGIN` distinguishes
that service from a standalone box. Leave it unset on a restored box. Imported subscription records remain available
for reconciliation. The local process neither starts new subscription terms nor applies the cloud read-only lock.

## Moving a till and recovering a box

1. Keep the source, encrypted profile and backup. Use the existing transfer service for the signed export and
   import. Confirm the destination has the shop, register, receipt ranges and fiscal identifiers. The signed download and
   preflight in v2 do not transfer authority.
2. Keep the old writer fenced. The importing destination also refuses shop changes until verification marks it ready.
   On a move notice even an already connected till repeats its handshake. Unsent documents stay queued.
   An ambiguous commit needs reconciliation at both ends before changing authority.
3. Configure the till with the trusted Ed25519 **public** JWK in `SHOPPER_RELOCATION_ISSUER`. Verify destination
   TLS on the trusted installation network. The signed v1 `reloc/1` message binds shop, device, destination,
   claim and expiry. The destination certificate is pinned on first connection. The claim is single-use.
4. Restart when prompted. The till retains its encryption key and changes the saved server and device credential.
   V1 archives omit session token hashes. A signed sign-in grant can restore a matching imported session, including
   an offline session's parent. Revocations and the original permission and time limits still apply. Reconcile
   the original queued sale, receipt and balanced journal at the destination before retiring the source.
   If verification fails, keep the existing profile and investigate the move record. Never delete the pending queue.
5. For a software rollback, stop the new writer, keep the expanded schema and use the previously verified package.
   Confirm that sales made after the upgrade, pending events and workflow ownership still agree before reopening.
   The [Day 3 guide](day3.md) describes the Linux package and recovery harness.

## Verification boundary

On 31 December 2026, the combined result was **837 distinct xUnit cases passed, 0 failed, 0 outstanding**.
The [fixture guide](day4/verification.md) explains how to reproduce the runs. The **Day 4 evidence** sheet
retains the earlier counts for comparison.

| Run | New passes | Evidence |
| --- | ---: | --- |
| Linux Release at `ca95b7d6` | 805 | All 620 methods ran or reported a conditional skip across 31 groups. The 837 cases included 32 skips. |
| Separate Linux fixtures at `ca95b7d6` | 30 | 20 signed licence, 6 browser, 3 published till and 1 update and rollback case. The repeated power-cut case counts once. |
| [Windows Actions run 52956082821](https://github.com/adzamkomladev/shopper/actions/runs/52956082821) at `2bed9ede` | 2 | Printer enumeration and invalid queue and COM handling passed. The Windows spooler delivered an 89-byte ESC/POS page to a file-backed queue, including the cut command. |

The Windows commit added only the workflow. Matching full case names, including theory arguments,
accounts for all 32 skips. The 48 standalone and 13 hosted browser scenarios overlap the managed
checks and are reported separately. The [workflow inventory](day4/workflows.md) describes the 21
binding families and box jobs. The 80 mapped and 11 lab-only screen entries describe shop readiness,
independently of the test count.

### What still needs physical or production verification

| Area | Evidence still needed |
| --- | --- |
| Till hardware | On representative Windows PCs, run a keyboard-only shift, check display scaling and scan latency under shop load. Check the scanner, scale, drawer, pole and second display. Print and cut paper over the intended USB or serial connection. Disconnect and retry without repeating the sale or drawer kick. |
| Installation and recovery | Verify trusted signed Windows installation, encrypted profile adoption, activation, updates and rollback against the deployed version. The Linux rollback used source snapshot `8408ae6c`. Test power and network loss, storage recovery and a spare-box restore on site. |
| Hosted service and box | Verify the intended Compose image, single service, TLS and proxy settings, relay publication and recovery under real connectivity. Exercise provider retries and delivery for each background job. |
| Payments and identity | Confirm merchant collection, settlement, payouts, refunds, renewal and signed callback routing with live providers. Verify licence issuance and replacement, identity and business reviews, private document access, email and SMS delivery. |
| Fiscal and tax | Check certified equipment, submission, rejection recovery and archived documents. Have the authorised operator reconcile the VAT return and confirm filing. |
| Shop transfer | Rehearse both directions with the deployed versions, trusted keys and approved shop data. Confirm source fencing, queued sales, receipt ranges, stock, journals, audit, payments and workflow ownership before operator acceptance. The lab tested signed transfers and device relocation separately. |

Keep the established service for relay fulfilment, pending v1 waits and changes of shop authority.
See [offline box activation](day4/local.md#activating-an-installed-box) for the request code, installation,
check-in and replacement steps. The same guide covers customer displays, signed downloads and evidence submission.
