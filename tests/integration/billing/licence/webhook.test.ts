import { expect, test } from "vite-plus/test";
import { eq, and } from "drizzle-orm";
import { defineCommand } from "@shopper/audit";
import {
  licencePurchase as purchase,
  auditLog,
  journalEntry,
  journalLine,
  ledgerAccount,
} from "@shopper/db-pg";
import { fromDecimal } from "@shopper/money";
import { buyer } from "../../../support/billing/licence";
import { db } from "../../../support/onboarding/world";

// Exercise the nonzero money path even while the release price is a placeholder.
const reprice = defineCommand({
  name: "test.reprice",
  async run(tx, ctx) {
    await tx
      .update(purchase)
      .set({ amount: fromDecimal("123.45") })
      .where(eq(purchase.orgId, ctx.orgId));
    return {};
  },
  audit: () => ({}),
});
test("wrong charge stays open; a matching signed event posts once even on replay", async () => {
  const owner = await buyer();
  const row = await (await owner.open()).json();
  await reprice(db, { orgId: owner.orgId, appVersion: "test" }, {});
  const wrong = await owner.pay(row.reference, fromDecimal("1"));
  expect(wrong.status).toBe(400);
  expect(await wrong.text()).toContain("mismatch");
  const status = async () =>
    (await db.select().from(purchase).where(eq(purchase.id, row.id)))[0]!.status;
  expect(await status()).toBe("open");
  for (const response of await Promise.all([
    owner.pay(row.reference, fromDecimal("123.45")),
    owner.pay(row.reference, fromDecimal("123.45")),
  ]))
    expect(response.status).toBe(200);
  expect(await status()).toBe("paid");
  expect(
    await db
      .select()
      .from(auditLog)
      .where(and(eq(auditLog.orgId, owner.orgId), eq(auditLog.command, "billing.licence.paid"))),
  ).toHaveLength(1);
  expect(
    await db
      .select({ key: ledgerAccount.systemKey, amount: journalLine.amount })
      .from(journalEntry)
      .innerJoin(journalLine, eq(journalLine.entryId, journalEntry.id))
      .innerJoin(ledgerAccount, eq(ledgerAccount.id, journalLine.accountId))
      .where(eq(journalEntry.sourceId, row.id))
      .orderBy(journalLine.amount),
  ).toEqual([
    { key: "licence_revenue", amount: fromDecimal("-123.45") },
    { key: "receivables", amount: fromDecimal("123.45") },
  ]);
});
