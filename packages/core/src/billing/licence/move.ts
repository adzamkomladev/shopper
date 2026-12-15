import { and, eq, gt, sql } from "drizzle-orm";
import * as v from "valibot";
import { v7 } from "uuid";
import { defineCommand } from "@shopper/audit";
import {
  licencePurchase as p,
  licenceRevocation as revoked,
  relayBox,
  type ShopperDatabase,
  type ShopperTransaction,
} from "@shopper/db-pg";
import { licence, licenceFromRequest } from "../../licence";
import { ManagementError } from "../../management";

export const moveLicence = defineCommand({
  name: "billing.licence.moved",
  async run(
    tx,
    ctx,
    input: { id: string; issuer: string; request: string; supportActorId?: string },
  ) {
    const current = and(eq(p.orgId, ctx.orgId), eq(p.licenceId, input.id));
    const [row] = await tx.select({ value: p.licence }).from(p).where(current);
    if (!row) throw new ManagementError("Licence not found");
    const old = v.parse(licence, row.value);
    const now = new Date();
    if (!input.supportActorId) {
      const [recent] = await tx
        .select({ id: revoked.licenceId })
        .from(revoked)
        .where(
          and(
            eq(revoked.orgId, ctx.orgId),
            eq(revoked.replacedBy, input.id),
            gt(revoked.revokedAt, new Date(now.getTime() - 30 * 86400000)),
          ),
        );
      if (recent)
        throw new ManagementError(
          "Contact support to move this licence again within 30 days.",
          409,
        );
    }
    const next = await licenceFromRequest(input.issuer, input.request, {
      id: v7(),
      org: ctx.orgId,
      site: old.site,
      terminals: old.terminals,
      maintenanceUntil: old.maintenanceUntil,
      issuedAt: now.toISOString(),
    });
    if (!next || next.machine === old.machine)
      throw new ManagementError("Paste the request code from the new box.", 400);
    await tx.insert(revoked).values({
      orgId: ctx.orgId,
      licenceId: old.id,
      replacedBy: next.id,
      revokedAt: now,
      reason: "moved",
    });
    await tx
      .update(relayBox)
      .set({ revokedAt: sql`coalesce(${relayBox.revokedAt},now())`, updatedAt: now })
      .where(and(eq(relayBox.orgId, ctx.orgId), eq(relayBox.licenceId, old.id)));
    await tx
      .update(p)
      .set({ licence: next, licenceId: next.id, machine: next.machine, updatedAt: now })
      .where(current);
    // A checkout already emailed to the owner must still renew the box that now holds this term.
    await tx
      .update(p)
      .set({ renewsLicenceId: next.id, updatedAt: now })
      .where(and(eq(p.orgId, ctx.orgId), eq(p.renewsLicenceId, old.id), eq(p.status, "open")));
    return { licence: next, previousMachine: old.machine };
  },
  audit: (input, result) => ({
    // Platform staff aren't members of the tenant, so their id cannot be its audit actor FK.
    ...(input.supportActorId ? { supportActorId: input.supportActorId } : {}),
    licenceId: input.id,
    replacedBy: result.licence.id,
    previousMachine: result.previousMachine,
    machine: result.licence.machine,
  }),
});

export async function licenceMoved(
  db: ShopperDatabase | ShopperTransaction,
  orgId: string,
  id: string,
) {
  const [row] = await db
    .select({ id: revoked.licenceId })
    .from(revoked)
    .where(and(eq(revoked.orgId, orgId), eq(revoked.licenceId, id)));
  return !!row;
}
