import { sql } from "drizzle-orm";
import {
  check,
  date,
  integer,
  jsonb,
  pgTable,
  text,
  timestamp,
  unique,
  uuid,
} from "drizzle-orm/pg-core";
import { tenant, moneyColumn, org } from "./base";

export const licenceRevocation = pgTable("licence_revocation", {
  licenceId: uuid("licence_id").primaryKey(),
  orgId: uuid("org_id")
    .notNull()
    .references(() => org.id),
  revokedAt: timestamp("revoked_at", { withTimezone: true }).notNull(),
  replacedBy: uuid("replaced_by").notNull().unique(),
  reason: text("reason").notNull(),
});

export const licencePurchase = pgTable(
  "licence_purchase",
  {
    ...tenant(),
    kind: text("kind", { enum: ["licence", "renewal"] })
      .notNull()
      .default("licence"),
    renewsLicenceId: uuid("renews_licence_id"),
    renewsUntil: date("renews_until"),
    reference: text("reference").notNull(),
    amount: moneyColumn("amount").notNull(),
    vat: moneyColumn("vat")
      .notNull()
      .default(sql`0`),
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
    unique().on(t.renewsLicenceId, t.renewsUntil),
    check(
      "purchase_kind",
      sql`(${t.kind}='licence' AND ${t.renewsLicenceId} IS NULL AND ${t.renewsUntil} IS NULL) OR (${t.kind}='renewal' AND ${t.renewsLicenceId} IS NOT NULL AND ${t.renewsUntil} IS NOT NULL AND ${t.licenceId} IS NULL)`,
    ),
    unique().on(t.licenceId),
    check("purchase_amount", sql`${t.amount} >= 0 AND ${t.amount} % 100 = 0`),
    check(
      "purchase_paid",
      sql`${t.status} IN ('open','paid') AND (${t.status} = 'paid') = (${t.paidAt} IS NOT NULL)`,
    ),
  ],
);
