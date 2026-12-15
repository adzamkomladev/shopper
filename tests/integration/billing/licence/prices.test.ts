import { expect, test } from "vite-plus/test";
import * as billing from "@shopper/core/billing";
import { toPesewas } from "@shopper/money";

test("the public box offers have checkout amounts and cannot ship with placeholder prices", () => {
  expect(billing.BOX_LICENCE_TERMS).toEqual({ terminals: 5, maintenanceMonths: 12 });
  for (const price of [billing.BOX_LICENCE, billing.BOX_SUPPORT_RENEWAL]) {
    expect(toPesewas(price)).toBeGreaterThanOrEqual(process.env.SHOPPER_RELEASE === "1" ? 1 : 0);
  }
});
