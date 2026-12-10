// v1.5 Day 53: the Online Orders add-on is a licence flag Shopper staff switch, and it is billed GHS 400 a month per
// site through the same billing workflow as a cloud subscription. Support must be current to switch it on; an unpaid
// add-on invoice (read-only after 14 days, as for a cloud shop) turns the box away from the relay until it is paid.
import { beforeAll, expect, test } from "vite-plus/test";
import { eq } from "drizzle-orm";
import * as schema from "@shopper/db-pg";
import { createApi } from "@shopper/api";
import { seedPlatformRoles } from "@shopper/auth";
import { issueInvoice } from "@shopper/core/billing";
import { fromDecimal } from "@shopper/money";
import { cookies, db, otherAuth, otherContext, request } from "../auth/setup";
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

test("the add-on starts a monthly subscription, invoiced GHS 400 per site with it on", async () => {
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
  expect(both.amount).toBe(fromDecimal("800"));
  // Only boxes with the add-on on, and not revoked, are billed.
  await asStaff(`/platform/relays/${tema.licence.id}/revoke`, "POST");
  expect((await invoice(osu.licence.org, "2027-02-01")).amount).toBe(fromDecimal("400"));
  // A month with the add-on off everywhere raises nothing to pay: void, so no checkout and no dunning.
  await addOn(osu, false);
  expect(await invoice(osu.licence.org, "2027-03-01")).toMatchObject({ status: "void", amount: 0 });
});

test("an unpaid add-on invoice turns the box away from the relay until it is paid", async () => {
  const box = await cloud.box();
  expect((await enrol(box, true)).status).toBe(201);
  expect((await cloud.send(box, "/relay/status")).status).toBe(200);
  const readOnly = (status: "read_only" | "active") =>
    db
      .update(schema.subscription)
      .set({ status })
      .where(eq(schema.subscription.orgId, box.licence.org));
  await readOnly("read_only");
  const refused = await cloud.send(box, "/relay/status");
  expect(refused.status).toBe(402);
  expect((await refused.json()).error).toMatch(/invoice is unpaid/);
  // Paying (the webhook settles the invoice and makes it active again) lets it back.
  await readOnly("active");
  expect((await cloud.send(box, "/relay/status")).status).toBe(200);
});
