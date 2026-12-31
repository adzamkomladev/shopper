# Day 4 · Closing the local gaps

## A new standalone shop

Use the installed box with its normal PostgreSQL configuration and an **empty** database. Leave
`SHOPPER_PUBLIC_ORIGIN` unset. Supply a private JSON document to `shopper setup` on standard input.
Include string fields `shopName`, `shopCode`, `name`, `email`, `password` (12–128 characters) and
`pin` (four to six decimal digits, including any leading zero). Keep the document out of command history
and logs. The command provisions one shop, an owner, initial store and branch, roles and defaults.
An existing shop or a hosted installation refuses this command. Use the transfer procedure for a restored shop.

Start the server normally. Sign in with the owner's email and password. In **Staff → Add colleague**, enter
the colleague's details, choose a role and set their password and till PIN. This requires shop-wide access to
manage users, roles and PINs. Restrict branch access before handing over credentials. Hosted shops use
**Invite colleague** and an expiring email link instead. Enrol each till from **Registers**.

In **Branches**, an unused branch can be moved to another store or removed after confirmation. The last
branch cannot be removed. Keep used branches in their historical store. Check outstanding enrolments,
staff restrictions, sales and inventory before changing a branch.

## Verification and corrections

Open **Business verification** on a service with a separate review organisation configured by
`SHOPPER_PLATFORM_ORG`. Set up Paystack's bank directory and the private receipts bucket. Browser origins
need permission to upload PDFs to that bucket. A standalone shop without a reviewer shows status only.
No shop can approve its own application.

For one director use **Submit for review**. For several, save the business draft, add each director
(up to ten), check the list and submit. Supply a registration certificate, TIN certificate and one Ghana
Card per director. Each must be a separate PDF up to 5 MiB. Choose the files in the browser or enter
their full local paths on the till. If storage is unavailable, restore the connection and select the file
again. The server checks each private file against its registered size and digest before accepting it.
Reviewers can request corrections. An approved business can start a renewal draft. Keep pending v1 reviews
with their original service and keep the existing payout account when renewing.

## Download or move a shop

Choose **Exports → Start inventory**. Refresh the list after the job finishes. The person who requested
it can choose **Download archive** with shop-wide export permission. The first successful download
captures a consistent snapshot, so start a new inventory for later edits. On a till enter a new save path
and choose **Save archive**. Existing files are protected. Keep the downloaded file private. The signature
protects integrity, and the archive contains personal and business records in readable form.

Local downloads support archives up to 64 MiB. A till waits up to two minutes for preparation and download.
If checking many remote documents takes longer, open the same inventory in the browser as the requesting user.
Use the existing transfer service for larger shops and
**all changes of authority**. A file download alone never moves a till. The retained transfer service
checks the signing relationship, applies the archive, reconciles the destination and issues relocation
credentials. The v2 preflight alone does not authorise import. Keep the original encrypted till profile.

On each peer, point the transfer service's `SHOPPER_S3_RECEIPTS_BUCKET` and the box's
`SHOPPER_RECEIPTS_BUCKET` at the same tenant-scoped receipts store, with the corresponding endpoint
and credentials. Upgraded peers carry registered fiscal bundles from PostgreSQL, the active verified
native receipt object (including a fiscal replacement) and stored credit notes. Restore missing documents
before retrying a blocked transfer. Do not copy staging directories or sign-in credentials. Check a native
receipt and a fiscal document on the destination before retiring the source.

## What remains outside the local lab

| Original task | Local path and evidence | External qualification |
| --- | --- | --- |
| Billing | Billing, renewal, callback recovery and legacy reference matching with fake providers | Merchant collection and callback routing |
| Branches | Branches, unused branch move and removal with historical safeguards | None specific |
| Catalogue imports | Catalogue, checked XLSX, CSV and pasted rows, then one audited batch | Split larger files into batches |
| Export | Exports, signed download and v1 file verification | Custody of production signing keys |
| Install | Linux package and fresh standalone setup | Signed Windows installer and actual target machines |
| KYB | Business verification, private upload, multi-director draft and separate reviewer | Provider access and production storage permissions |
| Licence | Billing and hosted box licence, local test issuer and machine binding | Live issuer and installed hardware |
| Move to cloud | Retained signed transfer and v2 till relocation | Real endpoints and cutover |
| Move to box | Retained reverse transfer, reconciliation and source fencing | Site restore and operator acceptance |
| Order queue | Orders, Reviews and Order payments, prior waits remain with their current owner | Merchant refunds and live relay |
| Payment settings | Payment provider, select a configured gateway and retry callbacks | Merchant credentials |
| Online settings | Online orders, stock buffer, local publication and storefront checks | Deployed relay and connectivity |
| Setup | First owner, Staff and Registers, password sign-in and PIN | On-site enrolment |
| Fiscal | Fiscal documents, simulated device and archived records | Certified device and live submission |
| VAT returns | VAT returns, monthly corrections and ledger comparison | Filing stays with the authorised operator |
| Till display | Customer display and pole display, local window and simulated output | Physical second display and pole display |
| Till settings | Till settings, local printer, scale, drawer and serial fixtures | Device drivers, serial ports and wiring |
| Till update | Package verification, upgrade, recovery and rollback rehearsal on Linux | Signed Windows update and device trust |
| Platform relays | Hosted operator console and isolated relay service | Independent live deployment |
