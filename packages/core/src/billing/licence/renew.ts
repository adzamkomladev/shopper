import { and, eq, sql } from "drizzle-orm";
import * as v from "valibot";
import { v7 } from "uuid";
import { defineCommand, enqueueAfterCommit } from "@shopper/audit";
import { licencePurchase as p, relayBox, user, type ShopperTransaction } from "@shopper/db-pg";
import { orgOwners } from "../../audit/anchor";
import { issueLicence, licence } from "../../licence";
import { ManagementError } from "../../management";
import { billingTotal, BOX_LICENCE_TERMS, BOX_SUPPORT_RENEWAL } from "../price";
import type { BillingCheckout } from "../types";
import type { RenewalParams } from "../schemas/base";

// The shared workflow port permits hyphens, not colons.
export const renewalId = (id: string, until: string) => `renewal-${id}-${until}`;
export const installRenewal = defineCommand({
  name: "billing.renewal.install",
  async run(
    _tx,
    _ctx,
    input: { renew: (value: unknown) => Promise<string | undefined>; value: unknown },
  ) {
    const licenceId = await input.renew(input.value);
    if (!licenceId) throw new ManagementError("Paste a newer licence for this box.", 400);
    return { licenceId };
  },
  audit: (_, result) => result,
});

export const recordRenewal = defineCommand({
  name: "billing.renewal.record",
  async run(_tx, _ctx, input: { licenceId: string; step: string }) {
    return input;
  },
  audit: (input) => input,
});

export const remindRenewal = defineCommand({
  name: "billing.renewal.remind",
  async run(tx, ctx, input: RenewalParams & { days: number; initialize?: BillingCheckout }) {
    const [original] = await tx
      .select()
      .from(p)
      .where(and(eq(p.orgId, ctx.orgId), eq(p.licenceId, input.licenceId)));
    if (!original || v.parse(licence, original.licence).maintenanceUntil !== input.maintenanceUntil)
      return { active: false, id: null };
    const owners = await orgOwners(tx, ctx.orgId);
    const [existing] = await tx
      .select()
      .from(p)
      .where(
        and(
          eq(p.orgId, ctx.orgId),
          eq(p.renewsLicenceId, input.licenceId),
          eq(p.renewsUntil, input.maintenanceUntil),
        ),
      );
    const id = existing?.id ?? v7();
    if (!existing) {
      if (!input.initialize || !owners[0]) throw new Error("Renewal checkout unavailable");
      const charge = billingTotal(BOX_SUPPORT_RENEWAL);
      const [owner] = await tx
        .select({ email: user.email })
        .from(user)
        .where(and(eq(user.orgId, ctx.orgId), eq(user.id, owners[0].id)));
      const checkout = await input.initialize({
        reference: id,
        amount: charge.amount,
        email: owner!.email,
        metadata: { purchaseId: id },
      });
      await tx.insert(p).values({
        id,
        orgId: ctx.orgId,
        kind: "renewal",
        reference: id,
        renewsLicenceId: input.licenceId,
        renewsUntil: input.maintenanceUntil,
        amount: charge.amount,
        vat: charge.vat,
        maintenanceMonths: BOX_LICENCE_TERMS.maintenanceMonths,
        terminals: original.terminals,
        checkoutUrl: checkout.url,
      });
    }
    for (const owner of owners)
      enqueueAfterCommit(tx, {
        id: v7(),
        orgId: ctx.orgId,
        v: 1,
        sequence: "0",
        type: "renewal.reminder",
        payload: { purchaseId: id, userId: owner.id },
      });
    return { active: true, id };
  },
  audit: (input, result) => ({
    licenceId: input.licenceId,
    days: input.days,
    purchaseId: result.id,
  }),
});

/** Reissue and settle inside the same webhook transaction. */
export async function extendSupport(
  tx: ShopperTransaction,
  row: typeof p.$inferSelect,
  issuer: string | undefined,
  at: Date,
) {
  if (!issuer) throw new Error("Licence issuer unavailable");
  const target = and(eq(p.orgId, row.orgId), eq(p.licenceId, row.renewsLicenceId!));
  const [original] = await tx
    .select({
      value: p.licence,
      until: sql<string>`(${row.renewsUntil}::date + make_interval(months => ${row.maintenanceMonths}))::date::text`,
    })
    .from(p)
    .where(target);
  const old = v.parse(licence, original?.value);
  if (old.maintenanceUntil !== row.renewsUntil)
    throw new ManagementError("Support already renewed", 409);
  const updated = await issueLicence(issuer, {
    ...old,
    issuedAt: at.toISOString(),
    maintenanceUntil: original!.until,
  });
  await tx.update(p).set({ licence: updated, updatedAt: at }).where(target);
  await tx
    .update(relayBox)
    .set({ maintenanceUntil: updated.maintenanceUntil, updatedAt: at })
    .where(and(eq(relayBox.orgId, row.orgId), eq(relayBox.licenceId, old.id)));
}
