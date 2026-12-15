// v1.5 Day 53: the Online Orders add-on is a licence flag Shopper staff switch, and it is billed GHS 400 a month per
// site through the same billing workflow as a cloud subscription. Support must be current to switch it on. Staff
// collect the invoice by hand: a relay org has no owner to pay through a checkout.
import { beforeAll, expect, test } from "vite-plus/test";
import { eq } from "drizzle-orm";
import * as schema from "@shopper/db-pg";
import { createApi } from "@shopper/api";
import { seedPlatformRoles } from "@shopper/auth";
import { billingId, issueInvoice, runBilling } from "@shopper/core/billing";
import { memoryWorkflow } from "@shopper/ports";
import { fromDecimal } from "@shopper/money";
import { cookies, db, otherAuth, otherContext, request } from "../auth/setup";
import { notifications } from "../../support/stock/queue";
import { relayCloud, relayRow, type Box } from "./support";

let cloud: Awaited<ReturnType<typeof relayCloud>>;
let staff: ReturnType<typeof createApi>;

beforeAll(async () => {
  cloud = await relayCloud();
  await db.update(schema.org).set({ slug: "shopper" }).where(eq(schema.org.id, otherContext.orgId));
  await seedPlatformRoles(db, otherContext, undefined);
  staff = createApi({
    database: db,
    platform: { orgSlug: "shopper" },
    licenceSigningKey: cloud.issuer.privateKey,
    authentication: otherAuth,
  });
});

const asStaff = (path: string, method = "GET", body?: unknown) =>
  request(staff, cookies.get("other")!, path, method, body);
const enrol = (box: Box, onlineOrders: boolean) =>
  asStaff("/platform/relays", "POST", { licence: box.licence, onlineOrders });
const addOn = (box: Box, onlineOrders: boolean) =>
  asStaff(`/platform/relays/${box.licence.id}`, "PATCH", { onlineOrders });
const subscriptionOf = async (orgId: string) =>
  (await db.select().from(schema.subscription).where(eq(schema.subscription.orgId, orgId)))[0];
const invoice = (orgId: string, periodStart: string) =>
  issueInvoice(db, { orgId, appVersion: "test" }, { periodStart });

test("Online Orders cannot be switched on once support has ended; off always can", async () => {
  const lapsed = await cloud.box({ maintenanceUntil: "2025-01-31" });
  const refused = await enrol(lapsed, true);
  expect(refused.status).toBe(409);
  expect((await refused.json()).error).toMatch(/support.*ended/i);
  expect(await relayRow(lapsed)).toBeUndefined();
  // Enrolled without the add-on, it still cannot be switched on, and nothing is billed.
  expect((await enrol(lapsed, false)).status).toBe(201);
  expect((await addOn(lapsed, true)).status).toBe(409);
  expect((await relayRow(lapsed))!.onlineOrders).toBe(false);
  expect(await subscriptionOf(lapsed.licence.org)).toBeUndefined();
  // A renewed licence (the same id, support moved on) is enrolled again and may switch it on.
  const renewed = await cloud.box({ id: lapsed.licence.id, org: lapsed.licence.org });
  expect((await enrol(renewed, false)).status).toBe(201);
  expect((await relayRow(renewed))!.maintenanceUntil).toBe("2099-12-31");
  expect((await addOn(renewed, true)).status).toBe(200);
  expect((await addOn(renewed, false)).status).toBe(200);
});

test("the add-on starts a monthly subscription, invoiced GHS 400 plus VAT per active site", async () => {
  const osu = await cloud.box({ site: "Osu Mart" });
  expect((await enrol(osu, true)).status).toBe(201);
  const plan = await subscriptionOf(osu.licence.org);
  expect(plan).toMatchObject({ status: "active" });
  // Billed from a month after the add-on starts, as a cloud shop from signup.
  const today = new Date().toISOString().slice(0, 10);
  expect(plan!.nextInvoiceOn > today).toBe(true);
  // A second box of the same shop (another site on its licence) is a second GHS 400.
  const tema = await cloud.box({ org: osu.licence.org, site: "Tema" });
  expect((await enrol(tema, true)).status).toBe(201);
  // Staff tell the two apart by each licence's own site, not the shop's name.
  const health: { orgId: string; site: string }[] = await (
    await asStaff("/platform/relays")
  ).json();
  expect(
    health
      .filter((row) => row.orgId === osu.licence.org)
      .map((row) => row.site)
      .sort((a, b) => a.localeCompare(b)),
  ).toEqual(["Osu Mart", "Tema"]);
  // Switching off and on again does not start a second subscription.
  await addOn(tema, false);
  await addOn(tema, true);
  expect(
    await db
      .select()
      .from(schema.subscription)
      .where(eq(schema.subscription.orgId, osu.licence.org)),
  ).toHaveLength(1);
  const both = await invoice(osu.licence.org, "2027-01-01");
  expect(both).toMatchObject({ status: "open", stores: 2, terminals: 0 });
  expect(both).toMatchObject({
    net: fromDecimal("800"),
    vat: fromDecimal("160"),
    amount: fromDecimal("960"),
  });
  // Only boxes with the add-on on, and not revoked, are billed.
  await asStaff(`/platform/relays/${tema.licence.id}/revoke`, "POST");
  expect(await invoice(osu.licence.org, "2027-01-01")).toEqual(both);
  expect(await invoice(osu.licence.org, "2027-02-01")).toMatchObject({
    net: fromDecimal("400"),
    vat: fromDecimal("80"),
    amount: fromDecimal("480"),
  });
  // A month with the add-on off everywhere raises nothing to pay: void, so no checkout and no dunning, and the
  // period's run is complete in PostgreSQL rather than left waiting.
  await addOn(osu, false);
  const periodStart = "2026-03-01";
  await runBilling(
    memoryWorkflow(billingId(osu.licence.org, periodStart)),
    {
      withDatabase: (run) => run(db),
      appVersion: "test",
      queue: notifications,
    },
    { orgId: osu.licence.org, periodStart },
  );
  const [raised] = await db
    .select()
    .from(schema.invoice)
    .where(eq(schema.invoice.orgId, osu.licence.org))
    .orderBy(schema.invoice.periodStart)
    .limit(1);
  expect(raised).toMatchObject({ periodStart, status: "void", vat: 0, amount: 0 });
  const [run] = await db
    .select()
    .from(schema.workflowRun)
    .where(eq(schema.workflowRun.instanceId, billingId(osu.licence.org, periodStart)));
  expect(run).toMatchObject({ status: "completed", currentStep: "settled" });
});

// A relay org has no owner to pay through a checkout, so staff collect the add-on by hand and an unpaid invoice never
// cuts a shop off from its online store.
test("an unpaid add-on invoice does not turn the box away", async () => {
  const box = await cloud.box();
  expect((await enrol(box, true)).status).toBe(201);
  expect((await cloud.send(box, "/relay/status")).status).toBe(200);
  const readOnly = (status: "read_only") =>
    db
      .update(schema.subscription)
      .set({ status })
      .where(eq(schema.subscription.orgId, box.licence.org));
  await readOnly("read_only");
  expect((await cloud.send(box, "/relay/status")).status).toBe(200);
});
