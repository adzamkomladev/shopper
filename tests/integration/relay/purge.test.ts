// v1.5 Day 53: the cloud keeps a relay order only as long as the shop's owner says. A finished order older than the
// box's purge period (default 30 days, published with the shop row) is deleted with every row that points at it; one
// still under way, one inside the period, or one whose refund has not gone out stays. The daily watchdog runs it on
// relay orgs only.
import { afterAll, beforeAll, expect, test } from "vite-plus/test";
import { and, eq, inArray, sql } from "drizzle-orm";
import * as schema from "@shopper/db-pg";
import {
  cancelStoreOrder,
  finishStoreOrder,
  handOverStoreOrder,
  recordPick,
  startPicking,
} from "@shopper/core/orders";
import { purgeRelayOrders, saveOnlineSettings } from "@shopper/core/relay";
import { runWatchdog } from "@shopper/core/reports";
import { inboxWorld } from "../../support/relay/inbox";

let w: Awaited<ReturnType<typeof inboxWorld>>;
const quiet = { send: async () => {} };
const DAY = 86_400_000;
beforeAll(async () => {
  w = await inboxWorld();
  await w.stock(w.f.products.oil, 80);
}, 180_000);
afterAll(async () => w?.close());

const oil = () => ({ lines: [{ productId: w.f.products.oil, quantityThousandths: 1_000 }] });
const relay = () => w.f.world.db;
const context = () => ({ orgId: w.orgId, appVersion: "test" });
/** Paid, taken, picked and handed over on the box, then reported: completed on the relay. */
async function completed() {
  const order = await w.f.paid(oil());
  await w.run();
  await startPicking(w.box, w.ctx, { id: order.id });
  for (const line of (await w.f.lines(order)).filter((row) => row.productId))
    await recordPick(w.box, w.ctx, {
      id: order.id,
      lineId: line.id,
      pickedThousandths: line.quantityThousandths,
    });
  await finishStoreOrder(w.box, w.ctx, quiet, order.id);
  await handOverStoreOrder(w.box, w.ctx, quiet, order.id);
  await w.run();
  expect((await w.relayOrder(order.id))?.status).toBe("completed");
  return order;
}
/** Finished `days` ago on the relay. */
const age = (id: string, days: number) =>
  relay()
    .update(schema.onlineOrder)
    .set({ updatedAt: new Date(Date.now() - days * DAY) })
    .where(eq(schema.onlineOrder.id, id));
/** Every relay row that names the order. */
async function traces(id: string) {
  const db = relay();
  const payments = await db
    .select({ id: schema.orderPayment.id })
    .from(schema.orderPayment)
    .where(eq(schema.orderPayment.orderId, id));
  const counts = await Promise.all([
    db.select().from(schema.onlineOrder).where(eq(schema.onlineOrder.id, id)),
    db.select().from(schema.onlineOrderLine).where(eq(schema.onlineOrderLine.orderId, id)),
    db.select().from(schema.onlineOrderEvent).where(eq(schema.onlineOrderEvent.orderId, id)),
    db.select().from(schema.stockHold).where(eq(schema.stockHold.orderId, id)),
    db.select().from(schema.stockMovement).where(eq(schema.stockMovement.orderId, id)),
    db.select().from(schema.onlineOrderPick).where(eq(schema.onlineOrderPick.orderId, id)),
    db.select().from(schema.orderReview).where(eq(schema.orderReview.orderId, id)),
    payments.length
      ? db
          .select()
          .from(schema.orderRefund)
          .where(
            inArray(
              schema.orderRefund.orderPaymentId,
              payments.map((row) => row.id),
            ),
          )
      : [],
  ]);
  return counts.reduce((sum, rows) => sum + rows.length, payments.length);
}

test("a finished relay order past the period is purged with everything that names it; the rest stay", async () => {
  const old = await completed();
  const recent = await completed();
  const underway = await w.f.paid(oil());
  await w.run();
  // Cancelled by the shop: refunded on the relay. Its refund is sent, so it may go.
  const refunded = await w.f.paid(oil());
  await w.run();
  await cancelStoreOrder(w.box, w.ctx, quiet, refunded.id);
  await w.run();
  expect((await w.relayOrder(refunded.id))?.status).toBe("refunded");
  // Another refunded one whose money has not gone back yet: it stays until it has.
  const owed = await w.f.paid(oil());
  await w.run();
  await cancelStoreOrder(w.box, w.ctx, quiet, owed.id);
  await w.run();
  await w.f.sendRefunds();
  await relay().update(schema.orderRefund).set({ status: "processed" })
    .where(sql`${schema.orderRefund.orderPaymentId} IN (
      SELECT id FROM order_payment WHERE order_id = ${refunded.id})`);
  await relay().update(schema.orderRefund).set({ status: "requested" })
    .where(sql`${schema.orderRefund.orderPaymentId} IN (
      SELECT id FROM order_payment WHERE order_id = ${owed.id})`);
  for (const order of [old, underway, refunded, owed]) await age(order.id, 31);
  await age(recent.id, 29);
  expect(await traces(old.id)).toBeGreaterThan(3);

  const result = await purgeRelayOrders(relay(), context(), { now: new Date() });
  expect([...result.purged].sort()).toEqual([old.id, refunded.id].sort());
  expect(await traces(old.id)).toBe(0);
  expect(await traces(refunded.id)).toBe(0);
  for (const order of [recent, underway, owed])
    expect(await w.relayOrder(order.id), order.id).toBeDefined();
  // The box keeps its own record of the sale.
  expect((await w.boxOrder(old.id))?.status).toBe("completed");
  // Audited by count and ids: no shopper's name or phone in the payload.
  const [audit] = await relay()
    .select({ payload: schema.auditLog.payload })
    .from(schema.auditLog)
    .where(
      and(eq(schema.auditLog.orgId, w.orgId), eq(schema.auditLog.command, "relay.orders.purged")),
    );
  expect(audit?.payload).toEqual({ days: 30, count: 2, ids: expect.any(Array) });
  // Nothing left to purge: no second audit row.
  expect((await purgeRelayOrders(relay(), context(), { now: new Date() })).purged).toEqual([]);
});

test("the box's purge period travels with its publish and the relay purges by it", async () => {
  await saveOnlineSettings(w.box, w.ctx, { body: { onlineOrders: true, purgeDays: 7 } });
  await w.run();
  const days = async () =>
    (
      await relay()
        .select({ days: schema.org.relayPurgeDays })
        .from(schema.org)
        .where(eq(schema.org.id, w.orgId))
    )[0]!.days;
  expect(await days()).toBe(7);
  const order = await completed();
  await age(order.id, 8);
  const fresh = await completed();
  await age(fresh.id, 6);
  const purged = (await purgeRelayOrders(relay(), context(), { now: new Date() })).purged;
  expect(purged).toContain(order.id);
  expect(purged).not.toContain(fresh.id);
  // A box that sends no period (before Day 53) leaves the relay's as it is.
  await saveOnlineSettings(w.box, w.ctx, { body: { onlineOrders: true, purgeDays: 9 } });
  let stripped = 0;
  await w.run((path, init) => {
    if (path.split("?")[0] !== "/relay/publish") return undefined;
    const body = JSON.parse(init.body as string);
    for (const row of body.shop ?? []) stripped += delete row.purgeDays ? 1 : 0;
    return w.relay(path, { method: "POST", body: JSON.stringify(body) }) as never;
  });
  expect(stripped).toBe(1);
  expect(await days()).toBe(7);
});

test("a charge still in flight keeps its order; a box still holding a purged order gives it back", async () => {
  // Expired on the relay while its charge may still settle: the late refund needs the payment row, so it stays.
  const pending = await w.f.paid(oil());
  await relay()
    .update(schema.orderPayment)
    .set({ status: "pending", confirmedAt: null })
    .where(eq(schema.orderPayment.orderId, pending.id));
  await relay()
    .update(schema.onlineOrder)
    .set({ status: "expired" })
    .where(eq(schema.onlineOrder.id, pending.id));
  // Taken by the box, then refunded on the relay while the box was away (as a timed-out order is) and purged.
  const away = await w.f.paid(oil());
  await w.run();
  expect((await w.boxOrder(away.id))?.status).not.toBe("refunded");
  await relay()
    .update(schema.onlineOrder)
    .set({ status: "refunded" })
    .where(eq(schema.onlineOrder.id, away.id));
  for (const order of [pending, away]) await age(order.id, 31);
  const result = await purgeRelayOrders(relay(), context(), { now: new Date() });
  expect(result.purged).toContain(away.id);
  expect(result.purged).not.toContain(pending.id);
  expect(await w.relayOrder(pending.id)).toBeDefined();
  // The box names it as open; the relay no longer holds it, so the box gives back what it held.
  await w.run();
  expect((await w.boxOrder(away.id))?.status).toBe("refunded");
});

test("the watchdog purges relay orgs only", async () => {
  const order = await completed();
  await age(order.id, 40);
  const watchdog = () =>
    runWatchdog(
      {
        withDatabase: (run) => run(relay()),
        anchors: { start: async () => {}, send: async () => {} },
        storeDays: { start: async () => {}, send: async () => {} },
        appVersion: "test",
      },
      new Date(),
    );
  await relay().update(schema.org).set({ mode: "full" }).where(eq(schema.org.id, w.orgId));
  await watchdog();
  expect(await w.relayOrder(order.id)).toBeDefined();
  await relay().update(schema.org).set({ mode: "relay" }).where(eq(schema.org.id, w.orgId));
  await watchdog();
  expect(await w.relayOrder(order.id)).toBeUndefined();
});
