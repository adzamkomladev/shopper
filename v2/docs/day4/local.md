# Day 4 · Closing the local gaps

## A new standalone shop

On a licensed installation, [activate the box](#activating-an-installed-box) **before setup**. The box
uses the signed purchasing shop ID for the new shop. Check that Billing shows the intended shop before
issuing the file. Use the installed box with its normal PostgreSQL configuration and an **empty** database. Leave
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

## Activating an installed box

Use a standalone build published with `-p:SHOPPER_LICENCE_ISSUER=<public-key>`, where the value is the
base64url public part of the hosted Ed25519 issuer key. The key is pinned at build time. Keep the private issuer
key on the hosted service. Development builds without a pin do not enforce a licence. Do not distribute those
builds to licensed shops. Licensed builds refuse both `demo` and `demo online` to keep sample users and
tax details out of the purchasing organisation.

Run the commands as the box service identity. Use the same private, persistent `SHOPPER_LICENCE_DIR`
for the service and the commands, outside the release directory. For the Linux service use
`/var/lib/shopper/licence`. Existing installations can keep their previous directory. The default for manual
runs is `.shopper/licence` under the working directory. Preserve `/etc/machine-id` or the stable file set by
`SHOPPER_MACHINE_ID_FILE`. Never transfer the box private key to the hosted service.

1. Run `shopper licence request`. The first run creates a private `box.key`. A repeat prints the same request.
   If a key has been lost, restore the original or have support move the entitlement to a replacement box.
2. On a connected device, open **Billing → Box licence** for the purchasing shop, verify payment, paste the
   request and download the issued file. Support must move a licence already bound to another machine.
3. Carry the file back and run `shopper licence install < licence.json`. This also installs a renewed file.
   The box checks the signature, machine and local key before replacing the file. The request and installation
   work without internet or a running database. Keep an encrypted backup of the installation state.
4. For a new installation, complete [shop setup](#a-new-standalone-shop). Sign in, open **Billing** and check the number of registers. Revoke an unused register before adding another
   if the seat limit has been reached. Already enrolled tills can keep trading.
5. Check in before 60 days have elapsed since issue or the last signed confirmation. Billing warns after
   30 days. Set `SHOPPER_LICENCE_URL` to the hosted HTTPS origin, then run `shopper licence check-in`.
   The box signs a request to `/licence/confirmations`. Keep its clock accurate to within five minutes.
   The issuer verifies the box key and checks for a move. A moved licence must be activated on the replacement.
   A paid support renewal is included when available. With a separately obtained signed check-in receipt,
   use `shopper licence confirm < confirmation.json` instead. Expired check-in
   stops new enrolments and office edits. Sign-in, reading records and existing till sales remain available.
   After recovery, reopen Billing and retry the refused edit. Yearly support expiry is separate.

If the installed file belongs to another shop, restore the original licence and matching box key. Leave
the database IDs, audit history and queued sales intact. If an earlier installation used a different shop
ID, have support reconcile it before any move. A matching ID establishes which shop signed transfers
belong to. The transfer service still refuses to replace a live hosted organisation. Have support verify
the original departure and destination status before cutover.

## Connecting a customer display

In **Till settings**, enable the customer screen on an extended desktop. On Linux X11, the customer window
uses a separate RandR monitor on the same desktop. Mirroring or opening an independent X screen does not
extend that desktop. If there is no separate monitor, the cashier window stays usable. Connect the monitor
and wait a few seconds. Check that the sale appears on the customer side and that the scanner still types into
the till. On systems with manual placement, move the window to the customer display. Test the pole display
separately using the configured serial device.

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
| Install | Signed Linux package, unrelated key refusal and fresh standalone setup | Signed Windows installer and actual target machines |
| KYB | Business verification, private upload, multi-director draft and separate reviewer | Provider access and production storage permissions |
| Licence | Offline activation, signed confirmation, Billing and register limits | Live issuer and installed hardware |
| Move to cloud | Retained signed transfer and v2 till relocation | Real endpoints and cutover |
| Move to box | Retained reverse transfer, reconciliation and source fencing | Site restore and operator acceptance |
| Order queue | Orders, Reviews and Order payments, prior waits remain with their current owner | Merchant refunds and live relay |
| Payment settings | Payment provider, select a configured gateway and retry callbacks | Merchant credentials |
| Online settings | Online orders, buffer, publication outage and signed retry | Deployed relay and connectivity |
| Setup | First owner, Staff and Registers, password sign-in and PIN | On-site enrolment |
| Fiscal | Fiscal documents, simulated device and archived records | Certified device and live submission |
| VAT returns | VAT returns, monthly corrections and ledger comparison | Filing stays with the authorised operator |
| Till display | Native X11 window placement and simulated pole output | Physical second display and pole display |
| Till settings | Scale, drawer and serial fixtures. Both [Windows printer tests](verification.md#windows-printers) passed with a file-backed queue | Shop drivers, serial ports, wiring, paper output and cutter |
| Till update | Package verification, upgrade, recovery and rollback rehearsal on Linux | Signed Windows update and device trust |
| Platform relays | Hosted operator console and retained publisher against a migrated box | Independent live deployment |

## Repeating installation and compatibility checks

Choose a new directory name under a private temporary folder and use a disposable database. The
[fixture guide](verification.md) gives the build and test commands. From the repository root, run
`vpx tests/support/licence/v2fixtures.ts <directory>` to generate an ephemeral test issuer and machine
states. The generator creates the directory itself. Keep it out of version control and evidence archives.
Build the standalone box with the public value in `issuer.pub`. The hosted test process uses a separate
build without a pin.

For the .NET licence tests set `SHOPPER_BOX` and `SHOPPER_LICENCE_CLI_BOX` to the absolute path of the
pinned executable, `SHOPPER_LICENCE_TESTS=1`, `SHOPPER_LICENCE_FIXTURES` to the fixture directory,
`SHOPPER_LICENCE_TEST_KEY` to the path of its temporary `issuer.private` and
`SHOPPER_LICENCE_COMMAND_FIXTURE` to the absolute path of `tests/support/licence/v2command.ts`.
Run the licence setup, enforcement, file and command classes separately from the normal development suite.
Point `SHOPPER_TEST_V2_BOX` at the unpinned NativeAOT executable for `tests/integration/licence/v2confirmation.test.ts`
and `tests/integration/relay/v2handoff.test.ts`. The relay test starts the executable with a clean environment
that omits `DOTNET_ROOT`. These compatibility checks use the previous protocol
against a v2 process. No production merchant credentials, registration files or shop data are needed.

For the local check-in round trip in `tests/integration/licence/v2checkin.test.ts`, point
`SHOPPER_TEST_V2_BOX` at the pinned test executable, `SHOPPER_TEST_LICENCE_FIXTURE` at the generated
`stale` directory, `SHOPPER_TEST_ISSUER_FILE` at the temporary private test key file and
`SHOPPER_TEST_ISSUER_PUBLIC` at the public key value. Only the disposable hosted subprocess receives
the signing key. Never configure a real standalone installation as its own issuer.
