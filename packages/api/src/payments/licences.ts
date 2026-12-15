import { and, eq } from "drizzle-orm";
import { buildInfo } from "@shopper/config";
import { payLicencePurchase, renewalId } from "@shopper/core/billing";
import { licencePurchase, workflowRun } from "@shopper/db-pg";
import { toPesewas } from "@shopper/money";
import type { invoiceWebhook } from "./invoices";
import type { ApiOptions } from "../types";

export async function licenceWebhook(
  options: ApiOptions,
  charge: Parameters<typeof invoiceWebhook>[1],
) {
  const [row] = await options
    .database!.select()
    .from(licencePurchase)
    .where(eq(licencePurchase.reference, charge.data.reference));
  if (!row) return undefined;
  if (charge.event !== "charge.success") return "ignored" as const;
  if (toPesewas(row.amount) !== charge.data.amount) return "mismatch" as const;
  await payLicencePurchase(
    options.database!,
    { orgId: row.orgId, appVersion: buildInfo.version },
    {
      id: row.id,
      key: `charge.success:${row.reference}`,
      at: new Date(),
      issuer: options.licenceSigningKey,
    },
  );
  if (options.renewal && row.renewsLicenceId) {
    // A moved checkout can be paid before the watchdog starts the replacement term.
    const id = renewalId(row.renewsLicenceId, row.renewsUntil!);
    const [run] = await options
      .database!.select({ status: workflowRun.status })
      .from(workflowRun)
      .where(and(eq(workflowRun.orgId, row.orgId), eq(workflowRun.instanceId, id)));
    if (run?.status === "waiting") await options.renewal.send(id, "renewal.paid", {});
  }
  return "paid" as const;
}
