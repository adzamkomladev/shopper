// Production webhooks reach the API through the shared runtime: paying an invoice there must also wake its billing
// period's workflow, so dunning stops at the settled step instead of waiting out its deadlines.
import { afterAll, beforeAll, expect, test } from "vite-plus/test";
import { v7 } from "uuid";
import { boxCache, boxRateLimiter } from "@shopper/adapters-box";
import { serveRuntime } from "@shopper/api/runtime";
import { billingId, deliverInvoiceEmail, invoiceAmount, issueInvoice } from "@shopper/core/billing";
import { billingTotal } from "@shopper/core/billing/price";
import * as schema from "@shopper/db-pg";
import { fromDecimal, money, toPesewas } from "@shopper/money";
import { goldenWorld } from "../../support/sales/golden/setup";
import { ids } from "../../support/till/sales";
import { baseURL, secret } from "../../support/api/portal";
import { signWebhook } from "../../../tooling/paystack/server";

const rateLimiter = boxRateLimiter();

let world: Awaited<ReturnType<typeof goldenWorld>>;
beforeAll(async () => {
  world = await goldenWorld();
}, 300_000);
afterAll(async () => world?.local.close());

test("the register ladder is net; four stores with four registers cost GHS 6,720 with VAT", () => {
  expect(invoiceAmount([1])).toBe(fromDecimal("550"));
  expect(invoiceAmount([3])).toBe(fromDecimal("1150"));
  expect(invoiceAmount([5])).toBe(fromDecimal("1650"));
  expect(invoiceAmount([1, 2])).toBe(fromDecimal("1400"));
  expect(invoiceAmount([0])).toBe(fromDecimal("550"));
  expect(billingTotal(invoiceAmount([4, 4, 4, 4]))).toEqual({
    net: fromDecimal("5600"),
    vat: fromDecimal("1120"),
    amount: fromDecimal("6720"),
  });
});

test("the invoice email shows the net, VAT and gross amount due", async () => {
  const invoice = await issueInvoice(world.db, world.command, { periodStart: "2026-03-01" });
  const sent: string[] = [];
  await deliverInvoiceEmail(
    {
      db: world.db,
      baseUrl: baseURL,
      mail: async (email) => {
        sent.push(email.plain);
        return "sent";
      },
    },
    {
      message: {
        id: v7(),
        orgId: ids.org,
        v: 1,
        sequence: "0",
        type: "invoice.issued",
        payload: { invoiceId: invoice.id, userId: ids.cashier },
      },
      attempts: 1,
      ack: async () => {},
      retry: async () => {},
    },
  );
  expect(sent[0]).toContain("Subtotal: GH₵ 550.00\nVAT: GH₵ 110.00\nAmount due: GH₵ 660.00");
});

test("an invoice paid through the runtime's webhook sends invoice.paid to its period's workflow", async () => {
  const periodStart = "2026-01-01";
  const id = v7();
  const amount = money(550 * 10_000);
  await world.db.insert(schema.invoice).values({
    id,
    orgId: ids.org,
    reference: id,
    periodStart,
    periodEnd: "2026-02-01",
    stores: 1,
    terminals: 1,
    amount,
  });
  // A pre-VAT invoice keeps its original checkout amount even when issuance is replayed.
  expect(await issueInvoice(world.db, world.command, { periodStart })).toMatchObject({
    id,
    net: amount,
    vat: 0,
    amount,
  });
  const sent: [string, string][] = [];
  const cache = boxCache(":memory:");
  const paystackSecret = "sk_test_runtime_billing";
  const body = JSON.stringify({
    event: "charge.success",
    data: {
      reference: id,
      status: "success",
      amount: toPesewas(amount),
      metadata: { invoiceId: id },
    },
  });
  try {
    const reply = await serveRuntime(
      new Request(`${baseURL}/webhooks/paystack`, {
        method: "POST",
        headers: { "x-paystack-signature": signWebhook(paystackSecret, body) },
        body,
      }),
      {
        database: world.db,
        cache: cache.cache,
        rateLimiter,
        secret,
        baseURL,
        orgId: ids.org,
        paystackSecret,
        billing: {
          start: async () => {},
          send: async (instance, type) => void sent.push([instance, type]),
        },
      },
    );
    expect(reply.status).toBe(200);
  } finally {
    cache.close();
  }
  expect(sent).toEqual([[billingId(ids.org, periodStart), "invoice.paid"]]);
});
