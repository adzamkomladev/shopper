import * as v from "valibot";
import { licence } from "@shopper/core/schemas";
const terms = { amount: v.number(), terminals: v.number(), maintenanceMonths: v.number() };
export const purchase = v.object({
  ...terms,
  id: v.string(),
  status: v.picklist(["open", "paid"]),
  checkoutUrl: v.string(),
  licence: v.nullable(licence),
});
export const offer = v.object({ ...terms, purchase: v.nullable(purchase) });
export type Offer = v.InferOutput<typeof offer>;
const url = v.pipe(v.string(), v.url());
export const downloads = v.object({
  installer: url,
  update: url,
  image: url,
  init: url,
  env: url,
  compose: url,
  till: url,
});
