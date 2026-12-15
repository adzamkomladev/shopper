import * as v from "valibot";
import { uuidV7Schema } from "@shopper/ports";

const isoDay = v.pipe(v.string(), v.isoDate());
export const renewalParams = v.object({
  orgId: uuidV7Schema,
  licenceId: uuidV7Schema,
  maintenanceUntil: isoDay,
});
export type RenewalParams = v.InferOutput<typeof renewalParams>;
export const renewalMessage = v.object({ purchaseId: uuidV7Schema, userId: uuidV7Schema });
export const activation = v.strictObject({ request: v.pipe(v.string(), v.maxLength(2048)) });
export const boxOptions = v.strictObject({
  extraTerminals: v.optional(
    v.pipe(v.number(), v.safeInteger(), v.minValue(0), v.maxValue(9999)),
    0,
  ),
  years: v.optional(v.picklist([1, 3]), 1),
});
export type BoxOptions = v.InferOutput<typeof boxOptions>;

/** One billing period's workflow: raised on `periodStart`, dunned until paid or read-only. */
export const billingParams = v.object({ orgId: uuidV7Schema, periodStart: isoDay });

/** An invoice email to the owner: raised, a reminder, or the back office turning read-only. */
export const invoiceMessage = v.object({
  type: v.picklist(["invoice.issued", "invoice.reminder", "invoice.read_only"]),
  payload: v.object({ invoiceId: uuidV7Schema, userId: uuidV7Schema }),
});

/** The Paystack checkout's webhook, carrying the invoice as its reference. */
export const invoiceCharge = v.object({
  reference: uuidV7Schema,
  amount: v.pipe(v.number(), v.safeInteger()),
});
