# From sign-up to your first sale

Open [Shopper](https://shopper-site.temtem.dev). Both options use the same Windows till.
Pick **Cloud** if you want Shopper to host your back office. Pick **Box** if your back
office and tills must work together on the shop network without internet.

## Cloud: monthly subscription

1. Choose **Start with Cloud**. Check **Cloud** on the form, create your shop and open the
   verification link in your email.
2. In the [setup wizard](cloud.md#2-the-setup-wizard), add the store, branch, tax details,
   at least one product with a price and the people who will sell it.
3. On the Till step, download the installer and make an enrolment code. When an invoice is
   due, pay from Billing in the [cloud portal](https://shopper.temtem.dev).

## Box: one-time licence

1. Choose **Buy a box licence**, check **Box** on the form and verify your email.
   Open [Downloads & licence](https://shopper.temtem.dev/billing/licence), choose
   **Pay with Paystack** and complete payment. If payment is still being confirmed,
   return to the page after Paystack confirms it. Keep your payment reference.
2. Download the till installer and choose [the Linux installer](box.md#1-install) or
   [Docker](box.md#install-with-docker). Install on the shop computer and save its setup code.
3. Open [local setup](https://shopper.local/setup), enter the setup code and fill in the shop,
   store and local owner details. Copy the **request code** to Downloads & licence on an
   internet-connected device. Download `licence.json` and paste its contents into the local wizard.
4. Sign in to the [local back office](https://shopper.local). Set up the branch, tax, products
   and staff there. Make an enrolment code under Organisation → Devices → **Enrol device**.

## At the register

1. Run the till installer on Windows. Check the server: the cloud portal for Cloud, or
   `https://shopper.local` for Box. Use **Change server** if needed, then enter the enrolment code.
2. Sign in, count the opening cash and open the shift. Scan an item, or press F2, search and
   press Enter. Check the price, press Ctrl+Enter, enter cash received and press F5 to charge.
3. Check the receipt and change. For the rest of the day, see the [cashier guide](../pilot/cashier.md)
   and [owner guide](admin.md).
