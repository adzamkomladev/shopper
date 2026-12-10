import { and, eq, inArray, lt, notExists, sql } from "drizzle-orm";
import type { AnyPgColumn } from "drizzle-orm/pg-core";
import { defineCommand, type CommandContext } from "@shopper/audit";
import {
  onlineOrder,
  onlineOrderAdjustment,
  onlineOrderEvent,
  onlineOrderLine,
  onlineOrderPick,
  orderPayment,
  orderRefund,
  orderReportLine,
  orderReview,
  org,
  stockHold,
  stockMovement,
  type ShopperDatabase,
} from "@shopper/db-pg";

const DAY_MS = 86_400_000;
/** Where an order ends: the box reported it done, or it never reached the box and has nothing left to do. */
const FINISHED = ["completed", "refunded", "cancelled", "expired"] as const;

/**
 * Deletes a relay org's finished online orders older than its box's purge period (v1.5 Day 53), with every row that
 * names them. One whose refund has not gone out yet, or whose charge is still in flight, stays. The box keeps the sale (and fiscalises it); the relay keeps
 * its journal entries and audit chain. Only a relay org is ever touched; with nothing due nothing is written.
 */
export async function purgeRelayOrders(
  db: ShopperDatabase,
  context: CommandContext,
  input: { now: Date },
) {
  const [shop] = await db
    .select({ mode: org.mode, days: org.relayPurgeDays })
    .from(org)
    .where(eq(org.id, context.orgId));
  if (shop?.mode !== "relay") return { purged: [] };
  const due = await db
    .select({ id: onlineOrder.id })
    .from(onlineOrder)
    .where(
      and(
        eq(onlineOrder.orgId, context.orgId),
        inArray(onlineOrder.status, [...FINISHED]),
        lt(onlineOrder.updatedAt, new Date(input.now.getTime() - shop.days * DAY_MS)),
        notExists(
          db
            .select({ id: orderRefund.id })
            .from(orderRefund)
            .innerJoin(orderPayment, eq(orderPayment.id, orderRefund.orderPaymentId))
            .where(
              and(
                eq(orderPayment.orderId, onlineOrder.id),
                sql`${orderRefund.status} <> 'processed'`,
              ),
            ),
        ),
        // A charge still in flight may yet settle, and its late refund needs the payment row to find the order.
        notExists(
          db
            .select({ id: orderPayment.id })
            .from(orderPayment)
            .where(
              and(
                eq(orderPayment.orderId, onlineOrder.id),
                inArray(orderPayment.status, ["pending", "otp"]),
              ),
            ),
        ),
      ),
    );
  if (!due.length) return { purged: [] };
  const done = await deleteOrders(db, context, { ids: due.map((row) => row.id), days: shop.days });
  return { purged: done.ids };
}

const deleteOrders = defineCommand({
  name: "relay.orders.purged",
  async run(tx, context, input: { ids: string[]; days: number }) {
    const mine = (table: { orgId: AnyPgColumn }, column: AnyPgColumn) =>
      and(eq(table.orgId, context.orgId), inArray(column, input.ids));
    // Children before parents: picks name lines, adjustments name refunds, refunds name payments.
    await tx.delete(onlineOrderPick).where(mine(onlineOrderPick, onlineOrderPick.orderId));
    await tx
      .delete(onlineOrderAdjustment)
      .where(mine(onlineOrderAdjustment, onlineOrderAdjustment.orderId));
    const payments = tx
      .select({ id: orderPayment.id })
      .from(orderPayment)
      .where(mine(orderPayment, orderPayment.orderId));
    await tx
      .delete(orderRefund)
      .where(
        and(eq(orderRefund.orgId, context.orgId), inArray(orderRefund.orderPaymentId, payments)),
      );
    await tx.delete(orderPayment).where(mine(orderPayment, orderPayment.orderId));
    for (const table of [
      onlineOrderEvent,
      stockHold,
      stockMovement,
      orderReview,
      orderReportLine,
      onlineOrderLine,
    ])
      await tx.delete(table).where(mine(table, table.orderId));
    await tx.delete(onlineOrder).where(mine(onlineOrder, onlineOrder.id));
    return { days: input.days, count: input.ids.length, ids: input.ids };
  },
  // Ids only: the purged orders' shoppers are not named in the chain.
  audit: (_input, output) => output,
});
