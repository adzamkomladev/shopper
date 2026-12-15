import { and, eq, sql } from "drizzle-orm";
import * as v from "valibot";
import { v7 } from "uuid";
import { defineCommand } from "@shopper/audit";
import { licencePurchase as purchase, org } from "@shopper/db-pg";
import { decodeRequest, licenceFromRequest } from "../../licence/request";
import { licence } from "../../licence/schemas/base";
import { ManagementError } from "../../management";

type Issue = { id: string; request: string; issuer: string; now: Date };
export class PaymentRequired extends Error {}

export const issuePurchasedLicence = defineCommand({
  name: "billing.licence.issued",
  async replay(tx, ctx, input: Issue) {
    const [row] = await tx
      .select()
      .from(purchase)
      .where(
        and(eq(purchase.id, input.id), eq(purchase.orgId, ctx.orgId), eq(purchase.kind, "licence")),
      );
    if (!row) throw new ManagementError("Purchase not found");
    if (!row.paidAt) throw new PaymentRequired("Pay for the licence before activating it.");
    if (!row.licence) return undefined;
    const decoded = decodeRequest(input.request);
    if (!decoded.success) throw new ManagementError("Invalid request code", 400);
    if (decoded.output.machine !== row.machine)
      throw new ManagementError("This licence already belongs to another box.", 409);
    return { output: v.parse(licence, row.licence) };
  },
  async run(tx, ctx, input: Issue) {
    const [row] = await tx
      .select({
        site: org.name,
        terminals: purchase.terminals,
        maintenanceUntil: sql<string>`((${purchase.paidAt} AT TIME ZONE 'UTC') + make_interval(months => ${purchase.maintenanceMonths}))::date::text`,
      })
      .from(purchase)
      .innerJoin(org, eq(org.id, purchase.orgId))
      .where(and(eq(purchase.id, input.id), eq(purchase.orgId, ctx.orgId)));
    const issued = await licenceFromRequest(input.issuer, input.request, {
      ...row!,
      org: ctx.orgId,
      id: v7(),
      issuedAt: input.now.toISOString(),
    });
    if (!issued) throw new ManagementError("Invalid request code", 400);
    await tx
      .update(purchase)
      .set({ licence: issued, licenceId: issued.id, machine: issued.machine })
      .where(and(eq(purchase.id, input.id), eq(purchase.orgId, ctx.orgId)));
    return issued;
  },
  audit: (_, result) => ({ licenceId: result.id, machine: result.machine }),
});
