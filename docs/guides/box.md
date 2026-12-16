# Installing a Shopper box

One computer on your shop network runs the back office and serves your tills. You can buy and
activate on a different device with internet access, even if the shop itself is offline.

## Buying and activating

The perpetual licence costs GHS 20,000 for one store with up to five registers. Add GHS 3,500
per extra register. Support and updates are required for year one: GHS 6,000 for one year or
GHS 15,000 for three years prepaid. Checkout adds 20% VAT. With five registers and one year
of support, you pay GHS 31,200 including VAT. Annual renewal is GHS 7,200 including VAT.
If you let support lapse, your installed version keeps running.

Self-installation uses your own hardware. Separately priced options before VAT are one day
of on-site setup (GHS 1,500), a hardware bundle (GHS 6,540), a pre-imaged spare (GHS 3,120)
and data migration (GHS 2,500). Remote support requires your own internet and Tailscale access.
Check your agreement for included hours. Extra work costs GHS 150 per hour before VAT.

1. On [Shopper](https://shopper-site.temtem.dev), choose **Compare plans** and set **Registers per store**
   to estimate your first-year cost before VAT. Choose **Buy a box licence** or open
   [sign-up with Box selected](https://shopper.temtem.dev/signup?offer=box). Check the offer,
   register and verify your email.
2. On [Downloads & licence](https://shopper.temtem.dev/billing/licence), choose the extra registers
   and support term for your order. The estimate does not carry over. Check the price, then choose
   **Pay with Paystack** and complete payment. If you see
   **Confirming your payment**, keep the reference and return to the page after payment clears.
3. Download the Windows till installer and the files for **one** installation method below.
   If a link expires, reopen Downloads & licence for a fresh one.
4. Once installed, the box shows a request code. Use it in the portal to get your signed
   `licence.json` as described under [First boot](#2-first-boot). The setup code from the
   installer is separate: it lets you create the local owner account.

## What you need

- **The box**: an x86-64 PC with Ubuntu Server 24.04, wired to the shop network. Give it a fixed or reserved LAN
  address (for example `192.168.1.20`): registers that enrol by address follow that address.
- **For an offline install**, put the versioned `.run` file on a USB stick. It carries PostgreSQL 18,
  Caddy, Avahi and backup tools. For Docker, see the additional requirements below.
- **The registers**: Windows 10 or 11, 64-bit, with the Shopper till installer.

## 1. Install

Use the full file name from your download in place of `shopper-box-installer-VERSION.run`.

```bash
sudo sh shopper-box-installer-VERSION.run
```

The installer checks Shopper's signature on every file before it touches the machine, then creates the `shopper`
user and database, writes `/etc/shopper/box.env` with fresh secrets, starts everything and runs
`shopper-box doctor`. It ends by printing a one-time **setup code**: write it down.

## Install with Docker

Use a Linux x86-64 host with Docker Engine and the Compose plugin, not Docker Desktop.
Allow ports 80 and 443 on the shop LAN and keep them free for Caddy. Avahi uses the host
network for `shopper.local`. The first start also needs PostgreSQL and Rivet images.
If you cannot pull them on the host, use the self-contained `.run` installer instead.

**The updater's Docker socket gives it root access to this computer.** It runs no network
listener and checks the signed update and image again before loading it. Keep the installation
folder private. Do not let other users edit the Compose file, `.env` or scripts.

1. Save `compose.yml`, `.env.example`, `init.sh` and `shopper-box-image-VERSION.tar` from
   the same release in a new private folder. Check that the hidden file is named `.env.example`.
2. In that folder, replace `VERSION` below with the number in the image file name, without a
   leading `v`. Save the **setup code** printed once by `init.sh`. It generates `.env` with
   new passwords. Keep it safe; running the script again leaves it alone.

   ```sh
   docker load -i shopper-box-image-VERSION.tar
   sh init.sh VERSION
   docker compose up -d
   docker compose exec box shopper-box doctor
   ```

3. Wait for `doctor.ok`. If the service is still starting, check `docker compose ps` and
   `docker compose logs box engine` and run the last command again.
   Run future Compose commands from the same directory. To stop and restart, use
   `docker compose down` then `docker compose up -d`. **Never use `down -v`**: it deletes
   the database, licence, machine identity, engine state and local certificate authority.

## 2. First boot

1. From any computer on the shop network, open https://shopper.local/setup. The browser warns about the
   certificate once: the box has its own. Confirm you are on the shop LAN and using the right computer.
   If the name does not resolve, use the reserved address, for example `https://192.168.1.20/setup`.
   With Docker, set `SHOPPER_AUTH_URL` in `.env` to that same origin (without `/setup`) if you use
   the address for sign-in. Run `docker compose up -d` after a change. On a host with multiple network
   cards you can also set `SHOPPER_INTERFACE` to the LAN interface name.
2. Enter the setup code, the shop and its first store, and the owner's name, email and password.
3. **Licence**: copy the request code to Downloads & licence in the cloud portal. Activate, download
   `licence.json` and paste its contents into the wizard. A USB stick can carry the code and file
   between computers. Keep the file; the portal can download it again for this machine.
4. The box is ready. The owner signs in at https://shopper.local and follows the
   [owner guide](admin.md) and the setup wizard, as in the cloud.

Activation works offline. For later check-ins, set `SHOPPER_LICENCE_URL=https://shopper-api.temtem.dev`
in `/etc/shopper/box.env` and restart `shopper-box`, or set it in Docker's `.env` and run
`docker compose up -d`. Use **Billing → Licence** to check in while connected. After 30 days
without confirmation the back office warns you; after 60 it becomes read-only until confirmed.
Tills continue selling. This is separate from the yearly support end date.

## 3. Registers

1. Install Shopper on each register and start it. It finds `https://shopper.local` by itself and shows the box's
   name on the enrol screen.
2. If it does not (a Windows network set to _Public_ blocks the name), press **Change server** (Alt+S) and type the
   box's address.
3. Enrol with a code from Organisation → Devices → _Enrol device_ (`N`), as in the cloud.

## 4. Backups

On a native install backups run nightly at 02:30 once `/etc/shopper/backup.env` is in place. Each one is restored into a scratch
database and checked before it is uploaded encrypted. Shopper keeps the key to read them. An update refuses to install
until backups are set up.

For Docker, set `SHOPPER_BACKUP_RECIPIENT` to your age public recipient and `SHOPPER_BACKUP_REMOTE`
to a writable destination visible in the container, for example `/var/lib/shopper/backups`.
Keep the private key off the box. Run `docker compose up -d` then `docker compose exec -T box shopper-box backup`.
Check for `backup.uploaded`. Schedule that command on the host and copy local encrypted backups
off the machine. Docker runs a verified backup automatically before every update.

## 5. Updates

1. Download `shopper-box-update-VERSION.tgz` from Downloads & licence. For the native installer,
   put it on a USB stick and plug it into the box. For Docker, copy the file from the stick
   to your installation folder, then run `docker compose cp shopper-box-update-VERSION.tgz box:/var/lib/shopper/updates/`.
   Use the real file name. Leave the bundle packed.
2. The owner opens Organisation → **Billing** → Updates and chooses **Install now** or **After closing**.
3. The box backs itself up, switches to the new slot or Docker image and restarts. If it is not healthy within 90 seconds it
   goes back to the old version by itself, and Billing says why.

Updates built after the licence's maintenance date are refused. Tax rule packs always install.
To extend support, use the Paystack link in your reminder email. A box configured for online
check-ins receives its renewed licence at check-in. Otherwise, download `licence.json` again
and paste it under Billing → Licence.

## 6. Replacing a broken box

Stop using the old box. Install the spare and choose **Move to a new box** in Downloads & licence.
Paste the new request code and take the replacement licence to the spare. The move revokes the old
licence and keeps the existing support end date. Contact support if you need another move within 30 days.
Restore the last backup (see _Restore runbook_ in [deployment.md](../engineering/deployment.md))
and give the spare the old box's name and address. Registers
reconnect and send again any sales the backup missed.

## 7. Selling online

With the Online Orders add-on, Shopper keeps an online store for the shop, and the box keeps that store's catalogue
up to date.

1. Shopper staff set `SHOPPER_LICENCE_URL` (the Shopper API address) in `/etc/shopper/box.env` and restart
   `shopper-box`. For Docker, set it in `.env` and run `docker compose up -d`.
   Without it the box neither checks in nor talks to its online store. Then they enrol the box's licence
   and switch on the add-on. It needs support to be current, and it is billed
   GHS 400 a month for each box selling online, from a month after it is switched on. Shopper collects the add-on
   invoice directly; an unpaid invoice never stops the online store.
2. The owner opens Settings → **Online store** and turns on **Sell online from this box**. The box sends the whole
   catalogue once. After that it sends only what changes, within seconds of each change.
3. Choose what shoppers see:
   - A product appears online only when its own **Show online** is on, and its category and department are switched
     on on the same page.
   - Hiding a department hides every category under it.
4. Set **Keep back from the online store**: that many units of every product stay for the shelf. The online store
   shows a little less than you have (it rounds down to 1, 2, 3, 5, 10, 20, 50, 100 and so on), so it never sells
   what the shop cannot fill. A sell-out reaches the online store within seconds; restocks within a minute.

**What leaves your building** is listed at the bottom of the same page, field by field: names, SKUs, categories,
photos, prices, the shop's tax settings and rates, branches and their hours, how much each branch can sell, the
status of online orders the box took, and the receipts and points of customers who agreed. Cost prices, suppliers,
stock counts, sales history, staff, the audit log and every other customer never do. The page also sets how long
Shopper's cloud keeps a finished online order (completed, refunded or cancelled, with the shopper's name, phone and
address): 30 days unless you choose 1 to 365. After that it is deleted from the cloud each night; the box keeps its
own record of every sale. The box checks in every minute. If it goes quiet for 5 minutes while a
branch is open (power or internet down), the online store pauses ordering at that branch and keeps shoppers' carts;
it resumes by itself when the box is back.

If the box is off or offline when an order is paid, the order waits for it. After 30 minutes the shopper is texted
that they can cancel for a full refund or keep waiting; if they wait, the box takes the order as soon as it is back,
until the order's time slot ends (then the shopper is refunded).

Paid online orders come to the box within a minute and appear under **Online orders**, already accepted, with their
stock set aside. An order the branch cannot fill is turned down and the shopper is refunded and told by text. Pick an
online order in full, or cancel it: the shopper gets their money back. If a price changed after the shopper paid, the
order says so; charge what they paid. When the order is ready or handed over, the shopper is told. Handing an online
order over records its tax invoice on the box, like a till sale. An online order joins the in-store customer with the
same phone (a new customer is added when the shop has none).

Shoppers sign in to the online store with their phone. To let one see their till receipts and points there, open the
customer and turn on **Show receipts and points online** once they agree. Only those customers' receipts and points
leave the box; turning it off removes them from the online store within a minute.

If the page says the last update did not reach Shopper, the box keeps trying by itself. Turning the switch off and
on again sends the whole catalogue afresh.

## When something is wrong

- The installer stops and names what failed. If the engine or receipt renderer did not run, read
  `journalctl -u shopper-engine` and `journalctl -u shopper-box`.
- A box that would not start writes why to `/var/lib/shopper/updates/boot-error.txt`.
- Moving the shop to or from the cloud: the [migration guide](migration.md).
