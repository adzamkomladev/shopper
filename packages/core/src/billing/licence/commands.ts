import { and, eq } from "drizzle-orm";
import { v7 } from "uuid";
import { defineCommand } from "@shopper/audit";
import { licencePurchase, org, user } from "@shopper/db-pg";
import { ManagementError } from "../../management";
import { BOX_LICENCE, BOX_LICENCE_TERMS } from "../price";
import type { BillingCheckout } from "../types";

export const openLicencePurchase = defineCommand({
  name: "billing.licence.open",
  async replay(tx, ctx) {
    const [shop] = await tx.select({ mode: org.mode }).from(org).where(eq(org.id, ctx.orgId));
    if (shop?.mode !== "relay")
      throw new ManagementError("Choose Box at signup to buy a licence.", 409);
    const [existing] = await tx
      .select()
      .from(licencePurchase)
      .where(eq(licencePurchase.orgId, ctx.orgId));
    return existing ? { output: existing } : undefined;
  },
  async run(tx, ctx, input: { initialize: BillingCheckout; baseURL: string }) {
    const [owner] = await tx
      .select({ email: user.email })
      .from(user)
      .where(and(eq(user.orgId, ctx.orgId), eq(user.id, ctx.actorId!)));
    const id = v7();
    const checkout = await input.initialize({
      reference: id,
      email: owner!.email,
      amount: BOX_LICENCE,
      metadata: { purchaseId: id },
      callbackUrl: new URL("/billing/licence", input.baseURL).href,
    });
    const [row] = await tx
      .insert(licencePurchase)
      .values({
        orgId: ctx.orgId,
        id,
        reference: id,
        amount: BOX_LICENCE,
        ...BOX_LICENCE_TERMS,
        checkoutUrl: checkout.url,
      })
      .returning();
    return row!;
  },
  audit: (_, row) => ({ purchaseId: row.id, amount: row.amount }),
});
