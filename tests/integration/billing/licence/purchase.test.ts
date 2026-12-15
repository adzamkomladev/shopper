import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import { BOX_LICENCE, BOX_LICENCE_TERMS } from "@shopper/core/billing";
import { buyer } from "../../../support/billing/licence";
import { db } from "../../../support/onboarding/world";

test("a relay owner opens exactly one Paystack checkout, including concurrent retries", async () => {
  const owner = await buyer();
  const [a, b] = await Promise.all([owner.open(), owner.open()]);
  expect([a.status, b.status]).toEqual([200, 200]);
  const row = await a.json();
  expect(row).toMatchObject({
    status: "open",
    amount: BOX_LICENCE,
    ...BOX_LICENCE_TERMS,
    checkoutUrl: `https://checkout.paystack.test/${row.reference}`,
  });
  expect(await b.json()).toEqual(row);
  expect(
    (await db.execute(sql`select id from licence_purchase where org_id=${owner.orgId}`)).rows,
  ).toEqual([{ id: row.id }]);
});
test("a Cloud owner cannot buy a box licence", async () => {
  expect((await (await buyer("cloud")).open()).status).toBe(409);
});
