import { eq } from "drizzle-orm";
import { buildInfo } from "@shopper/config";
import { payLicencePurchase, renewalId } from "@shopper/core/billing";
import { licencePurchase } from "@shopper/db-pg";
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
  const saved = await payLicencePurchase(
    options.database!,
    { orgId: row.orgId, appVersion: buildInfo.version },
    {
      id: row.id,
      key: `charge.success:${row.reference}`,
      at: new Date(),
      issuer: options.licenceSigningKey,
    },
  );
  if (saved.paid && row.renewsLicenceId)
    await options.renewal?.send(
      renewalId(row.renewsLicenceId, row.renewsUntil!),
      "renewal.paid",
      {},
    );
  return "paid" as const;
}
