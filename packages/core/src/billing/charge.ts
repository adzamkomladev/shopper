import { and, eq, isNull, sql } from "drizzle-orm";
import {
  branch,
  device,
  deviceCredential,
  org,
  relayBox,
  store,
  type ShopperTransaction,
} from "@shopper/db-pg";
import { mulQty } from "@shopper/money";
import { invoiceAmount, RELAY_ADDON } from "./price";

/** A cloud org's month: its stores and live registers, priced by `invoiceAmount`. */
export async function cloudCharge(tx: ShopperTransaction, orgId: string) {
  // A register counts while it holds an unrevoked credential, enrolled and able to sell.
  const counts = await tx
    .select({ registers: sql<number>`count(${deviceCredential.id})::int` })
    .from(store)
    .leftJoin(branch, and(eq(branch.orgId, store.orgId), eq(branch.storeId, store.id)))
    .leftJoin(device, and(eq(device.orgId, branch.orgId), eq(device.branchId, branch.id)))
    .leftJoin(
      deviceCredential,
      and(
        eq(deviceCredential.orgId, device.orgId),
        eq(deviceCredential.deviceId, device.id),
        isNull(deviceCredential.revokedAt),
      ),
    )
    .where(eq(store.orgId, orgId))
    .groupBy(store.id);
  return {
    stores: counts.length,
    terminals: counts.reduce((sum, count) => sum + count.registers, 0),
    amount: invoiceAmount(counts.map((count) => count.registers)),
  };
}

/** A relay org's month (v1.5 Day 53): GHS 400 for each of its boxes with Online Orders on; undefined for any other org. */
export async function relaySites(tx: ShopperTransaction, orgId: string) {
  const [shop] = await tx.select({ mode: org.mode }).from(org).where(eq(org.id, orgId));
  if (shop?.mode !== "relay") return undefined;
  const [sites] = await tx
    .select({ count: sql<number>`count(*)::int` })
    .from(relayBox)
    .where(
      and(eq(relayBox.orgId, orgId), eq(relayBox.onlineOrders, true), isNull(relayBox.revokedAt)),
    );
  return { stores: sites!.count, terminals: 0, amount: mulQty(RELAY_ADDON, sites!.count * 1000) };
}
