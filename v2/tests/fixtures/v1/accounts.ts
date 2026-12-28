// Produces accounts.json and accounts.sql.gz from v1's own code: customers, account sales, points, an account payment
// and refunds. The dump is the shop before the first of them; the JSON holds every event v1 accepted and the rows it left.
//   cp v2/tests/fixtures/v1/accounts.ts tests/integration/v2accounts.test.ts
//   TEST_DATABASE_URL=... V2_POSTGRES=<container> V2_FIXTURES=$PWD/v2/tests/fixtures/v1 vp test --run tests/integration/v2accounts.test.ts
import { execFileSync } from "node:child_process";
import { writeFileSync } from "node:fs";
import { join } from "node:path";
import { gzipSync } from "node:zlib";
import { sql } from "drizzle-orm";
import { v7 } from "uuid";
import { expect, test } from "vite-plus/test";
import { add, money, mulRatio, sub } from "@shopper/money";
import { allocateRefund } from "../../packages/core/src/customers/credit/refunds";
import { refundPayout } from "@shopper/core/refunds";
import { tradingDay } from "../fixtures/sales/golden/day";
import { goldenWorld } from "../support/sales/golden/setup";
import { ringGolden } from "../support/sales/golden/run";
import { postRefund, refundEvent } from "../support/sales/refunds";
import { api, databaseConnectionString, deviceToken } from "../support/till/server";
import { pushEvents, syncHeaders } from "../support/till/requests";

const out = process.env.V2_FIXTURES!;
const CREDIT = 2_000_000;

/** Every record the events leave, as one text column. Ids that v1 makes up itself are left out. */
const queries = {
  customers: `SELECT concat_ws('|', id, name, phone, kind, business_name, tin, credit_limit, version, created_device_id IS NOT NULL) FROM customer ORDER BY 1`,
  sales: `SELECT concat_ws('|', id, content_hash, customer_id, receipt) FROM sale ORDER BY 1`,
  tenders: `SELECT concat_ws('|', sale_id, position, id, kind, amount, hold_id) FROM sale_tender ORDER BY 1`,
  holds: `SELECT concat_ws('|', id, kind, status, sale_id) FROM account_hold ORDER BY 1`,
  credit: `SELECT concat_ws('|', customer_id, kind, amount, sale_id, refund_id, hold_id, method, shift_id, reason, actor_id, occurred_at) FROM credit_entry ORDER BY 1`,
  loyalty: `SELECT concat_ws('|', customer_id, reason, points, sale_id, refund_id, hold_id, rate_bps, point_value, actor_id, occurred_at) FROM loyalty_entry ORDER BY 1`,
  refunds: `SELECT concat_ws('|', id, original_sale_id, content_hash, credit_note_number, tender_kind, tender_reference, gross, cash_rounding, total, account_credit, points_returned, points_value, occurred_at, receipt) FROM refund ORDER BY 1`,
  refundLines: `SELECT concat_ws('|', id, refund_id, original_line_id, product_id, quantity_thousandths, payload) FROM refund_line ORDER BY 1`,
  momoRefunds: `SELECT concat_ws('|', payment_id, refund_id, amount, status) FROM payment_refund ORDER BY 1`,
  stock: `SELECT concat_ws('|', sale_id, refund_id, refund_line_id, product_id, reason, quantity_thousandths, occurred_at) FROM stock_movement ORDER BY 1`,
  fiscal: `SELECT concat_ws('|', kind, sale_id, refund_id, invoice_number, status, payload) FROM fiscal_doc ORDER BY 1`,
  journal: `SELECT concat_ws('|', e.source, e.source_id, e.posted_on, e.memo, a.system_key, l.amount) FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id JOIN ledger_account a ON a.id = l.account_id ORDER BY 1`,
};

test("write the accounts fixtures", async () => {
  const world = await goldenWorld();
  const { db, session, scope } = world;
  const ring = async (name: string) =>
    (await ringGolden(world, tradingDay.find((s) => s.name === name)!))! as any;
  const business = {
    id: v7(), name: "Esi Mensah", phone: "0241112223", kind: "business", businessName: "Esi Trading Ltd", tin: "C0012345678",
  };
  const walkIn = { id: v7(), name: "Kofi Asante", phone: "0245556667", kind: "individual", businessName: null, tin: null };
  await db.execute(sql`UPDATE org SET loyalty_enabled = true, loyalty_earn_bps = 100, loyalty_point_value = 100 WHERE id = ${scope.orgId}`);
  await db.execute(sql`INSERT INTO customer (id, org_id, name, phone, kind, business_name, tin, credit_limit, kyc_verified_at)
    VALUES (${business.id}, ${scope.orgId}, ${business.name}, ${business.phone}, 'business', ${business.businessName}, ${business.tin}, ${CREDIT}, now())`);
  await db.execute(sql`INSERT INTO loyalty_entry (org_id, customer_id, reason, points, rate_bps, point_value, occurred_at)
    VALUES (${scope.orgId}, ${business.id}, 'earn', 150, 100, 100, '2026-10-01T09:00:00Z')`);
  const hold = async (kind: "credit" | "loyalty", size: number) => {
    const id = v7();
    await db.execute(sql`INSERT INTO account_hold (id, org_id, customer_id, kind, amount, points, point_value, branch_id, device_id, cashier_id)
      VALUES (${id}, ${scope.orgId}, ${business.id}, ${kind}, ${kind === "credit" ? size : null}, ${kind === "loyalty" ? size : null},
        ${kind === "loyalty" ? 100 : null}, ${scope.branchId}, ${scope.deviceId}, ${scope.cashierId})`);
    return id;
  };
  const cut = (event: any, customer: unknown, tenders: any[]) => ({
    ...event,
    sale: {
      ...event.sale, customer, tenders, cashRounding: 0, change: 0,
      total: event.sale.totals.gross, paid: event.sale.totals.gross,
    },
  });
  const onAccount = cut(await ring("two units card"), business, [{ id: await hold("credit", 240_000), kind: "credit", amount: 240_000 }]);
  const mixed = cut(await ring("mixed tax classes"), business, [
    { id: await hold("credit", 80_000), kind: "credit", amount: 80_000 },
    { id: await hold("loyalty", 100), kind: "loyalty", amount: 10_000, points: 100 },
    { id: v7(), kind: "cash", amount: 110_000 },
  ]);
  const created = { ...(await ring("cash with change")) };
  created.sale = { ...created.sale, customer: walkIn };
  const rounded = await ring("cash rounds up");
  const momo = await ring("exact MoMo");

  const database = new URL(databaseConnectionString()).pathname.slice(1);
  const dump = execFileSync(
    "docker",
    ["exec", process.env.V2_POSTGRES!, "pg_dump", "-U", "postgres", "--no-owner", "--no-privileges", "--rows-per-insert=200", database],
    { maxBuffer: 1 << 28 },
  );
  writeFileSync(join(out, "accounts.sql.gz"), gzipSync(dump.toString().replace(/^\\.*$/gm, ""), { level: 9 }));

  const sales = [onAccount, mixed, created, rounded, momo];
  for (const event of sales) {
    const answer = await pushEvents(api, [event], [{ sessionId: session.id, proof: session.proof }]);
    expect(await answer.json()).toMatchObject({ accepted: [{ localId: event.sale.id }], rejected: [] });
  }
  const payment = {
    requestId: v7(), proof: session.proof,
    payment: {
      v: 1, type: "account.payment",
      payment: {
        orgId: scope.orgId, sessionId: session.id, occurredAt: "2026-10-15T12:10:00.000Z", id: v7(), customerId: business.id,
        shiftId: v7(), method: "cash", amount: 50_000, reference: null,
      },
    },
  };
  const paid = await api.request("/sync/accounts/payments", { method: "POST", headers: syncHeaders(), body: JSON.stringify(payment) });
  expect(await paid.json()).toMatchObject({ accepted: { id: payment.payment.payment.id } });

  const refunds: any[] = [];
  let note = 100;
  const refund = async (
    event: any, picks: { line: number; before: number; after: number }[], tender: any,
    prior: { charged?: number; credited?: number; redeemed?: any; returned?: number; cash?: number } = {},
  ) => {
    const base = refundEvent(world as never, event.sale, picks, { tender });
    const gross = base.refund.totals.gross;
    const share = allocateRefund(gross, { charged: money(prior.charged ?? 0), credited: money(prior.credited ?? 0) },
      { redeemed: prior.redeemed ?? null, returned: prior.returned ?? 0 });
    const payout = refundPayout({
      kind: tender.kind, priorCash: money(prior.cash ?? 0), gross: sub(sub(gross, share.account), share.pointsValue), rounding: "10p",
    });
    note += 1;
    const full = {
      v: 4, type: "refund.recorded",
      refund: {
        ...base.refund, creditNoteNumber: `BR01-T01-${String(note).padStart(6, "0")}`, approvalId: null, accountCredit: share.account,
        pointsReturned: share.points, pointsValue: share.pointsValue, cashRounding: payout.cashRounding, total: payout.total,
      },
    };
    const answer = await postRefund(full, session.proof);
    expect(answer.body).toMatchObject({ accepted: { id: full.refund.id } });
    refunds.push({ event: full, accepted: answer.body.accepted });
    return { account: share.account, points: share.points, cash: sub(payout.total, payout.cashRounding) };
  };
  const cash = { kind: "cash" };
  const redeemed = { points: 100, value: mulRatio(money(10_000), 1, 1) };
  await refund(onAccount, [{ line: 0, before: 0, after: 1000 }], cash, { charged: 240_000 });
  const first = await refund(mixed, [{ line: 0, before: 0, after: 1000 }], cash, { charged: 80_000, redeemed });
  await refund(mixed, [{ line: 1, before: 0, after: 1000 }, { line: 2, before: 0, after: 1000 }], cash, {
    charged: 80_000, credited: add(first.account, money(0)), redeemed, returned: first.points, cash: first.cash,
  });
  const half = await refund(rounded, [{ line: 0, before: 0, after: 400 }], cash);
  await refund(rounded, [{ line: 0, before: 400, after: 1000 }], cash, { cash: half.cash });
  await refund(created, [{ line: 0, before: 0, after: 250 }], { kind: "card", reference: "SLIP-204" });
  await refund(momo, [{ line: 0, before: 0, after: 333 }], { kind: "momo", reference: "0241234567" });

  const rows: Record<string, string[]> = {};
  for (const [name, query] of Object.entries(queries)) {
    const found = await db.execute<Record<string, string>>(sql.raw(query));
    rows[name] = found.rows.map((row) => Object.values(row)[0]!);
  }
  writeFileSync(
    join(out, "accounts.json"),
    JSON.stringify(
      {
        identity: { ...scope, storeId: world.config.storeId, deviceToken },
        session: { id: session.id, proof: session.proof },
        customers: { business, walkIn }, sales, payment, refunds, queries, rows,
      },
      null, 1,
    ),
  );
  await world.local.close();
}, 120_000);
