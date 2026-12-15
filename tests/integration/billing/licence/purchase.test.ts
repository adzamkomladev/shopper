import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import { BOX_LICENCE_TERMS } from "@shopper/core/billing";
import { fromDecimal } from "@shopper/money";
import { generateKey } from "@shopper/core/licence";
import { code } from "../../../support/billing/licence";
import { buyer } from "../../../support/billing/licence";
import { db } from "../../../support/onboarding/world";

test("a relay owner opens exactly one Paystack checkout, including concurrent retries", async () => {
  const owner = await buyer();
  const [a, b] = await Promise.all([owner.open(), owner.open()]);
  expect([a.status, b.status]).toEqual([200, 200]);
  const row = await a.json();
  expect(row).toMatchObject({
    status: "open",
    amount: fromDecimal("31200"),
    vat: fromDecimal("5200"),
    ...BOX_LICENCE_TERMS,
    checkoutUrl: `https://checkout.paystack.test/${row.reference}`,
  });
  expect(await b.json()).toEqual(row);
  expect(
    (await db.execute(sql`select id from licence_purchase where org_id=${owner.orgId}`)).rows,
  ).toEqual([{ id: row.id }]);
});
test("the server prices extra terminals and three years instead of annual support", async () => {
  const owner = await buyer();
  const path = "/billing/licence/purchases";
  for (const body of [{ amount: 0 }, { extraTerminals: -1 }, { extraTerminals: 1.5 }, { years: 0 }])
    expect((await owner.call(path, body)).status).toBe(400);
  const row = await (await owner.call(path, { extraTerminals: 2, years: 3 })).json();
  expect(row).toMatchObject({
    amount: fromDecimal("50400"),
    vat: fromDecimal("8400"),
    terminals: 7,
    maintenanceMonths: 36,
  });
  expect((await owner.pay(row.reference, row.amount)).status).toBe(200);
  const issued = await owner.call(`${path}/${row.id}/licence`, {
    request: code("a".repeat(64), (await generateKey()).publicKey),
  });
  const until = new Date();
  until.setUTCFullYear(until.getUTCFullYear() + 3);
  expect(await issued.json()).toMatchObject({
    terminals: 7,
    maintenanceUntil: until.toISOString().slice(0, 10),
  });
});
test("a Cloud owner cannot buy a box licence", async () => {
  expect((await (await buyer("cloud")).open()).status).toBe(409);
});
