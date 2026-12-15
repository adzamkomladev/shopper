import { test, expect } from "vite-plus/test";
import { and, eq } from "drizzle-orm";
import { seedPlatformRoles } from "@shopper/auth";
import { serveRuntime } from "@shopper/api/runtime";
import { auditLog, org, relayBox } from "@shopper/db-pg";
import { generateKey, licenceStatus, signedRequest } from "@shopper/core/licence";
import { enrolRelay } from "@shopper/core/relay";
import { buildInfo } from "@shopper/config";
import { activeBox, buyer, issuer, code } from "../../../support/billing/licence";
import { db } from "../../../support/onboarding/world";

test("move revokes check-in and relay; only authorised support can move again within 30 days", async () => {
  const { owner, licence, key } = await activeBox();
  const staff = await buyer("cloud");
  const ctx = { orgId: staff.orgId, appVersion: "test" };
  await enrolRelay(db, ctx, { licence, onlineOrders: false, metadata: buildInfo });
  const [shop] = await db.select().from(org).where(eq(org.id, staff.orgId));
  staff.options.platform = { orgSlug: shop!.slug! };
  const machine = "b".repeat(64);
  const request = code(machine, (await generateKey()).publicKey);
  const path = `/billing/licence/${licence.id}/moves`;
  expect((await staff.call(path, { request })).status).toBe(404);
  const response = await owner.call(path, { request });
  expect(response.status).toBe(200);
  const next = await response.json();
  expect(next).toMatchObject({
    machine,
    org: owner.orgId,
    site: licence.site,
    terminals: licence.terminals,
    maintenanceUntil: licence.maintenanceUntil,
  });
  expect(next.id).not.toBe(licence.id);
  expect(
    (await licenceStatus({ issuer: issuer.publicKey, machine, licence: next, now: new Date() }))
      .state,
  ).toBe("valid");
  const check = await signedRequest(
    { key: key.privateKey, licence },
    "http://localhost/licence/confirmations",
    { method: "POST", body: "{}" },
  );
  expect((await serveRuntime(check, owner.options)).status).toBe(410);
  const [relay] = await db.select().from(relayBox).where(eq(relayBox.licenceId, licence.id));
  expect(relay!.revokedAt).toBeInstanceOf(Date);
  await expect(
    enrolRelay(db, ctx, { licence, onlineOrders: true, metadata: buildInfo }),
  ).rejects.toThrow("moved");
  expect(
    await db
      .select({ payload: auditLog.payload })
      .from(auditLog)
      .where(and(eq(auditLog.orgId, owner.orgId), eq(auditLog.command, "billing.licence.moved"))),
  ).toEqual([
    {
      payload: {
        licenceId: licence.id,
        replacedBy: next.id,
        previousMachine: licence.machine,
        machine,
      },
    },
  ]);
  const body = { request: code("c".repeat(64), (await generateKey()).publicKey) };
  expect((await owner.call(`/billing/licence/${next.id}/moves`, body)).status).toBe(409);
  const override = `/platform/licences/${next.id}/moves`;
  expect((await staff.call(override, body)).status).toBe(403);
  await seedPlatformRoles(db, ctx, undefined);
  const allowed = await staff.call(override, body);
  expect(allowed.status, await allowed.text()).toBe(200);
  expect((await (await owner.call("/billing/licence")).json()).purchase.licence.machine).toBe(
    "c".repeat(64),
  );
});
