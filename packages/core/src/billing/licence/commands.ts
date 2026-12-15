import { and, eq } from "drizzle-orm";
import { v7 } from "uuid";
import { defineCommand } from "@shopper/audit";
import { licencePurchase, org, user, paymentEvent, ledgerAccount } from "@shopper/db-pg";
import { postEntry, negate } from "../../ledger/post";
import { extendSupport } from "./renew";
import { ManagementError } from "../../management";
import { sub } from "@shopper/money";
import { boxQuote } from "../price";
import type { BoxOptions } from "../schemas/base";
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
      .where(and(eq(licencePurchase.orgId, ctx.orgId), eq(licencePurchase.kind, "licence")));
    return existing ? { output: existing } : undefined;
  },
  async run(tx, ctx, input: BoxOptions & { initialize: BillingCheckout; baseURL: string }) {
    const quote = boxQuote(input.extraTerminals, input.years);
    const [owner] = await tx
      .select({ email: user.email })
      .from(user)
      .where(and(eq(user.orgId, ctx.orgId), eq(user.id, ctx.actorId!)));
    const id = v7();
    const checkout = await input.initialize({
      reference: id,
      email: owner!.email,
      amount: quote.amount,
      metadata: { purchaseId: id },
      callbackUrl: new URL("/billing/licence", input.baseURL).href,
    });
    const [row] = await tx
      .insert(licencePurchase)
      .values({
        orgId: ctx.orgId,
        id,
        reference: id,
        amount: quote.amount,
        vat: quote.vat,
        terminals: quote.terminals,
        maintenanceMonths: quote.maintenanceMonths,
        checkoutUrl: checkout.url,
      })
      .returning();
    return row!;
  },
  audit: (_, row) => ({
    purchaseId: row.id,
    amount: row.amount,
    vat: row.vat,
    terminals: row.terminals,
    maintenanceMonths: row.maintenanceMonths,
  }),
});

type Payment = { id: string; key: string; at: Date; issuer?: string };
export const payLicencePurchase = defineCommand({
  name: "billing.licence.paid",
  async replay(tx, ctx, input: Payment) {
    const [seen] = await tx
      .select({ id: paymentEvent.id })
      .from(paymentEvent)
      .where(
        and(
          eq(paymentEvent.orgId, ctx.orgId),
          eq(paymentEvent.provider, "paystack"),
          eq(paymentEvent.key, input.key),
        ),
      );
    return seen ? { output: { id: input.id, paid: false } } : undefined;
  },
  async run(tx, ctx, input: Payment) {
    const [row] = await tx
      .update(licencePurchase)
      .set({ status: "paid", paidAt: input.at })
      .where(
        and(
          eq(licencePurchase.orgId, ctx.orgId),
          eq(licencePurchase.id, input.id),
          eq(licencePurchase.status, "open"),
        ),
      )
      .returning();
    if (!row) throw new ManagementError("Purchase not open", 409);
    if (row.kind === "renewal") await extendSupport(tx, row, input.issuer, input.at);
    await tx.insert(paymentEvent).values({
      orgId: ctx.orgId,
      provider: "paystack",
      key: input.key,
      reference: row.reference,
      kind: "charge.success",
    });
    // Only relay orgs selling a licence need the revenue account.
    await tx
      .insert(ledgerAccount)
      .values({
        orgId: ctx.orgId,
        code: "4090",
        name: "Box licence revenue",
        type: "income",
        systemKey: "licence_revenue",
      })
      .onConflictDoNothing({ target: [ledgerAccount.orgId, ledgerAccount.systemKey] });
    await postEntry(tx, ctx, {
      source: "licence",
      sourceId: row.id,
      occurredAt: input.at,
      memo: row.kind === "licence" ? "Box licence" : "Box support renewal",
      lines: [
        { account: "receivables", amount: row.amount },
        { account: "licence_revenue", amount: negate(sub(row.amount, row.vat)) },
        { account: "vat", amount: negate(row.vat) },
      ],
    });
    return { id: row.id, paid: true };
  },
  audit: (_, row) => ({ purchaseId: row.id }),
});
