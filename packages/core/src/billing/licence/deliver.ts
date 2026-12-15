import { and, eq } from "drizzle-orm";
import * as v from "valibot";
import { licencePurchase as p, org, user } from "@shopper/db-pg";
import { formatGHS } from "@shopper/money";
import type { Delivery } from "@shopper/ports";
import { formatDay } from "@shopper/utils";
import { renderEmail } from "../../emails";
import type { NotificationDeps } from "../../notifications/types";
import { renewalMessage } from "../schemas/base";

export async function deliverRenewal(deps: NotificationDeps, delivery: Delivery) {
  if (!deps.mail) return delivery.retry();
  const msg = v.parse(renewalMessage, delivery.message.payload);
  const [row] = await deps.db
    .select({ purchase: p, name: org.name, email: user.email })
    .from(p)
    .innerJoin(org, eq(org.id, p.orgId))
    .innerJoin(user, and(eq(user.orgId, p.orgId), eq(user.id, msg.userId)))
    .where(
      and(
        eq(p.orgId, delivery.message.orgId),
        eq(p.id, msg.purchaseId),
        eq(p.kind, "renewal"),
        eq(p.status, "open"),
      ),
    );
  if (!row) return delivery.ack();
  const link = row.purchase.checkoutUrl;
  const heading = "Renew your Box support";
  const text = `Support ends on ${formatDay(row.purchase.renewsUntil!)}. Renew for ${row.purchase.maintenanceMonths} months for ${formatGHS(row.purchase.amount)} including ${formatGHS(row.purchase.vat)} VAT to keep updates and Online Orders available. Your box keeps selling without renewal.`;
  await deps.mail({
    email: row.email,
    subject: `${row.name}: ${heading}`,
    link,
    ...renderEmail({
      preheader: text,
      shop: row.name,
      heading,
      blocks: [{ kind: "text", text }],
      action: { label: "Renew with Paystack", url: link },
      footnote: "Download your updated licence from Downloads & licence if your box is offline.",
    }),
    attachments: [],
  });
  await delivery.ack();
}
