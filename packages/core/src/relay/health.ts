import { and, asc, eq, isNull, sql } from "drizzle-orm";
import { onlineOrder, org, relayBox, subscription, type ShopperDatabase } from "@shopper/db-pg";

/**
 * Every enrolled box as Shopper staff watch it (v1.5 Day 53): its site, add-on and support, when it last beat and how
 * long its last run took to bring the relay up to date, when it last published, how many paid orders wait for it to
 * take them (and since when), and where its add-on billing stands. Sites that need a look come first.
 */
export async function relayHealth(db: ShopperDatabase) {
  const waiting = db
    .select({
      orgId: onlineOrder.orgId,
      count: sql<number>`count(*)::int`.as("count"),
      oldest: sql<Date>`min(${onlineOrder.paidAt})`.as("oldest"),
    })
    .from(onlineOrder)
    .where(and(eq(onlineOrder.status, "paid"), isNull(onlineOrder.relayAckedAt)))
    .groupBy(onlineOrder.orgId)
    .as("waiting");
  const rows = await db
    .select({
      licenceId: relayBox.licenceId,
      orgId: relayBox.orgId,
      // Boxes enrolled before Day 53 have no site of their own: the shop's name stands in.
      site: sql<string>`coalesce(${relayBox.site}, ${org.name})`,
      onlineOrders: relayBox.onlineOrders,
      revokedAt: relayBox.revokedAt,
      maintenanceUntil: relayBox.maintenanceUntil,
      lastSeenAt: relayBox.lastSeenAt,
      publishLagMs: relayBox.publishLagMs,
      lastPublishedAt: relayBox.lastPublishedAt,
      waiting: sql<number>`coalesce(${waiting.count}, 0)`,
      oldestWaitingAt: waiting.oldest,
      billing: subscription.status,
    })
    .from(relayBox)
    .innerJoin(org, eq(org.id, relayBox.orgId))
    .leftJoin(waiting, eq(waiting.orgId, relayBox.orgId))
    .leftJoin(subscription, eq(subscription.orgId, relayBox.orgId))
    .orderBy(asc(waiting.oldest), asc(relayBox.lastSeenAt), asc(org.name));
  // The aggregate comes back as text from a subquery; one shape for the dashboard.
  return rows.map((row) => ({
    ...row,
    waiting: Number(row.waiting),
    oldestWaitingAt: row.oldestWaitingAt ? new Date(row.oldestWaitingAt) : null,
  }));
}
