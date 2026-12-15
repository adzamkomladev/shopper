import { test, expect } from "vite-plus/test";
import { and, eq } from "drizzle-orm";
import { auditLog } from "@shopper/db-pg";
import { licenceStatus, generateKey } from "@shopper/core/licence";
import { BOX_LICENCE_TERMS } from "@shopper/core/billing";
import { buyer, issuer, code } from "../../../support/billing/licence";
import { db } from "../../../support/onboarding/world";

test("the paid term binds to one machine, with safe replay and a redacted audit", async () => {
  const owner = await buyer();
  const row = await (await owner.open()).json();
  const key = await generateKey();
  const machine = "a".repeat(64);
  const request = code(machine, key.publicKey);
  const issue = (request: string) =>
    owner.call(`/billing/licence/purchases/${row.id}/licence`, { request });
  expect((await issue(request)).status).toBe(402);
  expect((await owner.pay(row.reference, row.amount)).status).toBe(200);
  expect((await issue("broken")).status).toBe(400);
  const issued = await (await issue(request)).json();
  expect(issued).toMatchObject({
    org: owner.orgId,
    site: "Ama Mart",
    terminals: BOX_LICENCE_TERMS.terminals,
    machine,
    key: key.publicKey,
  });
  expect(
    (await licenceStatus({ licence: issued, issuer: issuer.publicKey, machine, now: new Date() }))
      .state,
  ).toBe("valid");
  expect(await (await issue(request)).json()).toEqual(issued);
  expect((await issue(code("b".repeat(64), key.publicKey))).status).toBe(409);
  expect((await issue(request)).status).toBe(429);
  expect(
    await db
      .select({ payload: auditLog.payload })
      .from(auditLog)
      .where(and(eq(auditLog.orgId, owner.orgId), eq(auditLog.command, "billing.licence.issued"))),
  ).toEqual([{ payload: { licenceId: issued.id, machine } }]);
});
