import { expect, test } from "vite-plus/test";
import { eq, and } from "drizzle-orm";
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

test("wrong charge stays open; a matching signed event posts once even on replay", async () => {
  const owner = await buyer();
  const row = await (await owner.open()).json();
  const wrong = await owner.pay(row.reference, fromDecimal("26000"));
  expect(wrong.status).toBe(400);
  expect(await wrong.text()).toContain("mismatch");
  const status = async () =>
    (await db.select().from(purchase).where(eq(purchase.id, row.id)))[0]!.status;
  expect(await status()).toBe("open");
  for (const response of await Promise.all([
    owner.pay(row.reference, fromDecimal("31200")),
    owner.pay(row.reference, fromDecimal("31200")),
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
    { key: "licence_revenue", amount: fromDecimal("-26000") },
    { key: "vat", amount: fromDecimal("-5200") },
    { key: "receivables", amount: fromDecimal("31200") },
  ]);
});
