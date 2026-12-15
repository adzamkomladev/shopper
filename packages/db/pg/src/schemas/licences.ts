import { sql } from "drizzle-orm";
import { check, integer, jsonb, pgTable, text, timestamp, unique, uuid } from "drizzle-orm/pg-core";
import { tenant, moneyColumn } from "./base";

export const licencePurchase = pgTable(
  "licence_purchase",
  {
    ...tenant(),
    reference: text("reference").notNull(),
    amount: moneyColumn("amount").notNull(),
    terminals: integer("terminals").notNull(),
    maintenanceMonths: integer("maintenance_months").notNull(),
    status: text("status", { enum: ["open", "paid"] })
      .notNull()
      .default("open"),
    checkoutUrl: text("checkout_url").notNull(),
    paidAt: timestamp("paid_at", { withTimezone: true }),
    licenceId: uuid("licence_id"),
    machine: text("machine"),
    licence: jsonb("licence"),
  },
  (t) => [
    unique().on(t.reference),
    unique().on(t.licenceId),
    check("purchase_amount", sql`${t.amount} >= 0 AND ${t.amount} % 100 = 0`),
    check(
      "purchase_paid",
      sql`${t.status} IN ('open','paid') AND (${t.status} = 'paid') = (${t.paidAt} IS NOT NULL)`,
    ),
  ],
);
