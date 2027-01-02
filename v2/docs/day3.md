# Day 3 · Checkout, the online shop and box recovery

The native till and browser use the same pricing, tax, journal and shift rules. The desktop has its own encrypted
store. The browser relies on a connection to the shop’s server. See also the [Day 2 stock recovery rules](day2.md).

## At the register

| Task | Keys and behaviour |
| --- | --- |
| Find a product | F2, scan or type, arrows to choose, Enter to add. F3 or Alt+C goes to the basket. F4 edits quantity. |
| Correct a line | Alt+O changes its unit price. Alt+D applies a discount where permitted. Enter a reason and obtain approval when prompted. To increase a manager-approved quantity, restore the list price and ask again. Delete removes a line. |
| Pause a sale | F6 holds it. F7 recalls a sale. F11 asks before clearing. A held key cannot confirm a browser charge or empty the basket. |
| Identify a buyer | Alt+U finds a customer, Alt+I prepares an invoice, Alt+E edits an eligible record, Alt+R detaches it. Alt+A opens account payments. |
| Take payment | Ctrl+Enter moves to payment. Alt+1, 2 and 3 select cash, mobile money and card. Alt+5 and 6 select credit and points for eligible customers. Check the amount before pressing F5. |
| Run a shift | Alt+H opens the shift. Alt+K records cash moved to the safe. Alt+J records why the drawer was opened without a sale. Alt+S returns to checkout. |
| End a shift | Count the notes and coins, enter the card and mobile money totals and submit the blind count. A discrepancy may require a manager. The final Z report records the difference. |
| Previous purchases | Alt+P opens sales. Open the receipt to reprint it or start an eligible return. Keep the manager’s approval separate from the cashier session. |
| Ask another workstation | On a return, Alt+R switches to remote approval. Alt+A requests a decision or checks the answer. A manager can open **Approvals** and press F8 to refresh. Alt+B opens the list. |
| Help and sign-out | F1 opens help. Ctrl+Shift+L signs out. Use the labelled controls if a browser reserves a key. |

**When a browser charge is interrupted**, leave the tab open. Restore the LAN, then select **Check payment**.
Shopper asks the box about the original basket. It shows the receipt if the sale committed, or the basket if
it did not. A refresh keeps the pending reference in the same tab. Check the original sale before taking more
money. A wallet transfer can still be awaiting confirmation at the provider.

On the desktop, F10 shows the connection, unsent work, refused uploads and device state. F8 requests a sync.
A manager can open settings with Alt+T. Configure the printer, scanner, scale, pole display and customer screen
there. Match each serial port and speed to the device. F9 takes a stable scale reading. If a cable is unplugged,
reconnect it and check the status. Check the paper before repeating a failed print. A reprint must leave the
drawer closed and the original transaction intact.

In **Settings → Returns and shifts**, a manager can set a return window, require approval on every return and
choose the largest difference that can close without approval. The limit applies separately to cash, card and
mobile money. A count keeps its original limit. Browser registers use the v1 defaults of 30 days and GH₵5.00.

For remote approval, select the goods, choose a reason and ask while connected. The other person has 10 minutes
to answer in **Approvals**. Check their answer before paying out. An approval covers one return for that sale,
cashier, register, branch, reason and gross amount. A v2 request also lists the goods, quantities and
payment method. Change any of these and ask again. Older requests lack those details, so check them
with the cashier before approving. Focus the request and press Alt+A to approve or Alt+D to decline.
The cashier sees the reason you give. A manager present at the
register can use their PIN. An offline till needs that manager’s details already cached.

Enter card and MoMo machine totals after refunds. Use a minus sign when a machine refunded more
than it collected. Cash counts are quantities of notes and coins and cannot go below zero. Only report
readers see the expected amounts during a disputed count. After close, shift readers see the reports
for their register. A till with a negative machine total must upload that close to a v2 server before
returning to a v1 receiver.

A Z report records the till’s own view. If a sale or return is still pending or was refused, its amount may
be missing from the server’s journal. Check the F10 list and reconcile those documents against the journal
before signing off the day. The automated store-day comparison is part of the Day 4 reporting work.

## Receipts and private links

A native sale stores its original PDF in the encrypted profile. With storage configured the till uploads it
directly after sync. Checkout can continue when storage is unavailable. The box verifies the object against
the registered size and SHA-256 digest. Browser sales, online orders and credit notes keep their PDFs in
PostgreSQL. A fiscal acceptance issues a signed copy with the SDC identifier, counter, signature and QR code.
Epson and Bixolon printers use their QR commands. Xprinter models receive a bitmap sized for the paper.
After a full resync the till asks for signatures missing from its provisional sales and credit notes.
If the connection drops, the till retains its previous sync position. Uploads back off for up to an hour
when private storage is unavailable. Viewing a stored PDF reads the saved bytes. The base receipt and its historical tax remain unchanged.

For private S3 storage set `SHOPPER_RECEIPTS_ENDPOINT`, `SHOPPER_RECEIPTS_BUCKET`, `SHOPPER_RECEIPTS_ACCESS`,
`SHOPPER_RECEIPTS_SECRET` and `SHOPPER_RECEIPTS_REGION`. Use `auto` for R2 or the configured RustFS region
(usually `us-east-1`). The HTTPS endpoint must be reachable and trusted from both the server and the till.
Use `SHOPPER_SDC_URL` and `SHOPPER_SDC_KEY` for fiscal submission. Keep credentials on the server.

With customer management rights across the shop, open **Customers**, choose a customer, then **Statement links**.
Select the period, issue a private link and share it with the customer. Anyone with the link can see that
statement and download its PDF until expiry or revocation. Links expire after 30 days. Revoke a misdirected
link immediately by pressing **Revoke** and confirming the period. Keep `SHOPPER_LINK_SECRET` stable across upgrades so existing links still work.

## Hosted services

Deploy these settings on the appropriate server. Keep platform access and licence signing credentials off
shop boxes. Use the existing v1 signing material for a migrated service.

| Configuration | Purpose |
| --- | --- |
| `SHOPPER_PUBLIC_ORIGIN` | Iris HTTPS origin for registration and billing. Hosted staff sign-in requires a shop code even when this setting is absent. HTTP loopback is supported for tests. |
| `SHOPPER_STOREFRONT_ORIGIN` | Aster HTTPS origin for order callbacks and reviews. Defaults to the portal origin for existing installations. |
| `SHOPPER_TURNSTILE_SITE` and `SHOPPER_TURNSTILE_SECRET` | Optional bot check before sending an initial sign-in code or placing an order. Set both keys with the public origin and allow its hostname in the widget, or leave both keys empty. |
| `SHOPPER_SHOP_URL` | Optional dedicated v1 storefront origin. Point that host to Aster to forward old orders, review links and products to `SHOPPER_STOREFRONT_ORIGIN/shop/`. The two hosts must differ. |
| `SHOPPER_LINK_SECRET` | At least 32 characters for signed links and login codes. Protect as a secret. |
| `SHOPPER_EMAIL_KEY` and `SHOPPER_EMAIL_FROM` | Resend delivery for registration links and order mail. `SHOPPER_EMAIL_ADDRESS` overrides the service origin. |
| `SHOPPER_SMS_KEY` and `SHOPPER_SMS_FROM` | Arkesel delivery for shop account codes and order texts. `SHOPPER_SMS_ADDRESS` overrides the service origin. |
| `SHOPPER_PAYSTACK_KEY` and `SHOPPER_PAYSTACK_WEBHOOK_SECRET` | Paystack transactions and webhook verification. Configure `/api/webhooks/paystack` on the public service. |
| `SHOPPER_HUBTEL_CLIENT_ID`, `SHOPPER_HUBTEL_CLIENT_SECRET` and `SHOPPER_HUBTEL_MERCHANT_ACCOUNT` | Hubtel Receive Money credentials for a shop already configured to use Hubtel. |
| `SHOPPER_HUBTEL_CALLBACK_URL` | Public HTTPS URL ending in `/api/webhooks/hubtel`. An unsigned callback only triggers a status check. Shopper requires the matching reference and amount from Hubtel before confirming payment. |
| `SHOPPER_LICENCE_SIGNING_KEY` | Private Ed25519 JWK used by the hosted issuer for machine-bound `lic/1` licences. Keep separate from release signing keys. |
| `SHOPPER_PLATFORM_ORG` | UUID of the dedicated operator organization. Membership and platform permissions are both required. |

- At `/signup` the owner chooses Cloud or Box. The emailed link lasts 24 hours. Opening the link previews the
  request. Existing `/verify-registration` links still open with their original ID and token. Submitting
  the form completes it. Box owners use `/billing/licence` to pay and download their file.
  A payment return is checked against the provider before issuing a licence.
- On Aster at `/shop/<shop-code>` a shopper can browse, choose a slot, order, pay or cancel an eligible order. Keep the
  order link private. The account flow uses a phone code and supports saved addresses, points and receipts.
  Mobile money uses the order phone unless the shopper enters another wallet number. After starting a payment,
  check its status before using **Change payment**. You can also change the number while waiting for a code.
  Do not approve the earlier prompt. Switching methods leaves the original reference available for
  reconciliation. If both payments succeed, the first pays the order and the second is due back to the payer.
  For a disposable demo, Rose’s `demo online` seeds the database. Start Aster against that database to open `/shop/makola`. Rose’s online order settings control the box relay. The box itself has no public storefront.
- Staff with `payment.reconcile` can open **Payments** with Alt+Y or visit `/manage/payments`.
  Press F8 to refresh. Check the provider and reference for each missing charge or outstanding refund.
  A payment may arrive after an order expires. A late Paystack payment can start an automatic refund.
  An interrupted refund may already have reached the provider. Check the dashboard before taking action.
  Shopper checks a known Paystack refund ID daily for up to 14 days. The provider can still confirm it later.
- Delivery of order and review texts depends on SMS configuration. A text can arrive twice if the service
  stops between delivery and recording the result. A customer phone may start five sign-ins per hour.
  The shop shares a limit of 100 recent code sends across numbers, including resends.
- Hubtel payers approve on their phones. A cancelled order paid late is marked `refund_due`, and a till wallet
  refund is marked `manual`. Check the original transaction and send any amount still owed from the Hubtel
  dashboard. For a late or duplicate order payment, enter the completed Hubtel refund reference in
  **Payments** and select **Record completed refund**. This records the transfer and removes it from the list.
  It never sends money. Never repeat a transfer because a network reply went missing. Online card checkout and licence
  purchases still require Paystack.
- At `/platform`, `platform.tenant.read` allows shop and relay lookup. Use `platform.tenant.update` for release
  channels and box actions. Check unacknowledged orders and the last publish before pausing or revoking a relay.
  Shop history includes register activity, recent products, members, invitations, workflow steps, invoices and
  audit summaries. `platform.kyb.review` opens verification queues, oldest submissions first. Inspect the checks,
  documents, expiry dates and submission version. A rejection requires a note. Reload after any conflicting
  decision. A reviewer without shop read access cannot see the shop history. A shop reader without review
  access cannot see the documents. A revoked relay can still have its paid licence moved to a replacement
  machine. Check the replacement request code and the shop before confirming the move.

Recurring invoicing and settlement of legacy renewal checkouts belong to the Day 4 billing migration.
Keep the current billing worker and callback owner responsible for those renewals until the handover.
A new subscription row or a resumed relay alone does not start recurring billing on this build.

## Signed Linux box

The package includes the NativeAOT server, its native dependencies, built pages and a systemd unit. PostgreSQL 18,
TLS and the key directory have separate lifetimes. Back them up before upgrading. For a build from `v2/` use
the release environment’s private PEM key and distribute the public key separately.

```bash
(cd src/apps/iris && bun install --frozen-lockfile && bun run build)
dotnet publish src/apps/rose -c Release -r linux-x64 -o out/box
deploy/linux/package.sh out/box "$RELEASE_PRIVATE_KEY" out/shopper.tar.gz
```

On the target, provision PostgreSQL and a local reverse proxy with the shop certificate. Set `SHOPPER_DATABASE`
and the needed service settings in a protected `/etc/shopper/box.env`. The unit runs on `127.0.0.1:8080` and
keeps keys in `/var/lib/shopper/keys`. Stop an existing service during the maintenance window. Keep the archive
and its `.sig` side by side. Install with a public key provisioned by the release owner.

```bash
sudo deploy/linux/install.sh shopper.tar.gz /etc/shopper/release-public.pem
sudo install -m 0644 /opt/shopper/current/shopper.service /etc/systemd/system/shopper.service
sudo systemctl daemon-reload
sudo systemctl enable --now shopper.service
curl --fail http://127.0.0.1:8080/health
```

The installer verifies the complete package before switching `/opt/shopper/current`. Reinstall the previous
signed archive and restart the service to roll back a compatible application. Keep the expanded database and
existing keys. Reconnect tills and reconcile the original receipt numbers, uploads and open provider references.
[Docker Compose](../README.md#install-a-box) is also supported.

## Repeating the checks

Use a disposable PostgreSQL 18 database and the commands in the [README](../README.md#test). Build the web
assets first. The following variables enable the additional integration cases.

| Variable | Test input |
| --- | --- |
| `SHOPPER_TEST_POSTGRES` | PostgreSQL connection string without a database name. The fixture creates private databases. |
| `SHOPPER_BOX`, `SHOPPER_TILL` | Absolute paths to the published binaries. For headless tests, use the [scripted till build](day4/verification.md) with `CushtyDevTools=true`. |
| `SHOPPER_PREVIOUS_BOX` | Absolute path to a compatible earlier box for the update and rollback test. |
| `SHOPPER_PLAYWRIGHT` | Absolute path to Playwright with Chromium installed. Hosted browser tests start their own service and fake providers. |
| `SHOPPER_SHOTS`, `SHOPPER_LOAD_REPORT` | Output directory for browser captures and file for checkout latency, memory and database samples. |
| `SHOPPER_TEST_RUSTFS` | Disposable loopback RustFS used by `ReceiptUploadTests`. Use the test credentials from the fixture. |

Run `bash tests/deploy/package.sh out/box <image-tag>` with a locally built box image for the isolated package and
Compose tests. The test signs with a temporary key, checks a changed package is refused, starts the two
deployments in turn and exercises the single-process recovery path. It does not install a system service on the host.
