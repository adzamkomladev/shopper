// v1.5 Day 53: the relay's health, as Shopper staff see it per site. The box's heartbeat carries how long its run took
// to put everything on the relay (its own clock); each publish batch is stamped; the inbox depth is the paid orders the
// box has not taken yet, with the oldest one's age. (The staff route: relay/enrol.test.ts.)
import { afterAll, beforeAll, expect, test } from "vite-plus/test";
import { eq } from "drizzle-orm";
import * as schema from "@shopper/db-pg";
import { relayHealth } from "@shopper/core/relay";
import { inboxWorld } from "../../support/relay/inbox";

let w: Awaited<ReturnType<typeof inboxWorld>>;
beforeAll(async () => {
  w = await inboxWorld();
  await w.stock(w.f.products.oil, 50);
}, 180_000);
afterAll(async () => w?.close());

const oil = () => ({ lines: [{ productId: w.f.products.oil, quantityThousandths: 1_000 }] });
const box = async () =>
  (await w.f.world.db.select().from(schema.relayBox).where(eq(schema.relayBox.orgId, w.orgId)))[0]!;
const site = async () => (await relayHealth(w.f.world.db)).find((row) => row.orgId === w.orgId)!;
const beat = (body: unknown) =>
  w.relay("/relay/heartbeat?protocol=publish/1", { method: "POST", body: JSON.stringify(body) });

test("a run's heartbeat records how long it took; a publish records when", async () => {
  expect(await box()).toMatchObject({ publishLagMs: null, lastPublishedAt: null });
  const sent: string[] = [];
  await w.run((path, init) => {
    if (path.startsWith("/relay/heartbeat")) sent.push(init.body as string);
    return undefined;
  });
  const after = await box();
  expect(after.lastPublishedAt).toBeInstanceOf(Date);
  expect(after.lastSeenAt!.getTime()).toBeGreaterThanOrEqual(after.lastPublishedAt!.getTime());
  expect(after.publishLagMs).toBe(JSON.parse(sent[0]!).publishLagMs);
  expect(after.publishLagMs).toBeGreaterThanOrEqual(0);

  // A box from before Day 53 beats with nothing: no lag is claimed for it.
  expect((await beat({})).status).toBe(200);
  expect((await box()).publishLagMs).toBeNull();
  expect((await beat({ publishLagMs: 1_250 })).status).toBe(200);
  expect((await site()).publishLagMs).toBe(1_250);
  // Only the lag, and only a sane one: anything else is refused, not stored.
  for (const body of [{ publishLagMs: -1 }, { publishLagMs: 1.5 }, { cost: 3 }])
    expect((await beat(body)).status).toBe(400);
  expect((await box()).publishLagMs).toBe(1_250);
});

test("the inbox depth is the paid orders the box has not taken, and the oldest one's age", async () => {
  expect(await site()).toMatchObject({ waiting: 0, oldestWaitingAt: null });
  const first = await w.f.paid(oil());
  await w.f.paid(oil());
  const health = await site();
  expect(health.waiting).toBe(2);
  const [paid] = await w.f.world.db
    .select({ paidAt: schema.onlineOrder.paidAt })
    .from(schema.onlineOrder)
    .where(eq(schema.onlineOrder.id, first.id));
  expect(health.oldestWaitingAt).toEqual(paid!.paidAt);
  expect(health).toMatchObject({
    site: expect.any(String),
    onlineOrders: true,
    revokedAt: null,
    maintenanceUntil: "2099-12-31",
    // The add-on's subscription, started when it was switched on.
    billing: "active",
  });
  await w.run();
  expect(await site()).toMatchObject({ waiting: 0, oldestWaitingAt: null });
});
