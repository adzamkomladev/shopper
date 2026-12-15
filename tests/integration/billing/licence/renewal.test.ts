import { afterEach, test, expect, vi } from "vite-plus/test";
import { eq, and } from "drizzle-orm";
import * as adapters from "@shopper/adapters-box";
import { licencePurchase as p, workflowRun } from "@shopper/db-pg";
import { BOX_SUPPORT_RENEWAL } from "@shopper/core/billing";
import { runWatchdog } from "@shopper/core/reports";
import { licenceStatus } from "@shopper/core/licence";
import { activeBox, issuer } from "../../../support/billing/licence";
import { db, queue, mail, settle, DAY } from "../../../support/onboarding/world";

afterEach(() => vi.useRealTimers());
test.each([true, false])(
  "owners receive renewal reminders only while unpaid (pay early: %s)",
  async (early) => {
    const { owner, licence } = await activeBox();
    const until = Date.parse(licence.maintenanceUntil);
    vi.useFakeTimers({ toFake: ["Date", "setTimeout", "clearTimeout"] });
    vi.setSystemTime(until - 31 * DAY);
    const withDatabase = <T>(fn: (database: typeof db) => Promise<T>) => fn(db);
    const renewal = adapters.boxRenewalFlows({
      withDatabase,
      appVersion: "test",
      queue,
      paystack: owner.options.paystack,
    });
    owner.options.renewal = renewal;
    const idle = { start: async () => {}, send: async () => {} };
    await runWatchdog({ withDatabase, anchors: idle, storeDays: idle, renewal }, new Date());
    await settle();
    const mails = () =>
      mail.requests.filter((m) => m.subject.includes("support") && m.to.address === email);
    const email = mail.requests.at(-1)!.to.address;
    expect(mails()).toHaveLength(0);
    await settle(DAY);
    const renewalRows = () =>
      db
        .select()
        .from(p)
        .where(and(eq(p.orgId, owner.orgId), eq(p.kind, "renewal")));
    const [row] = await renewalRows();
    expect(row).toMatchObject({
      renewsLicenceId: licence.id,
      amount: BOX_SUPPORT_RENEWAL,
      status: "open",
    });
    expect(mails()).toHaveLength(1);
    expect(JSON.stringify(mails())).toContain(row!.checkoutUrl);
    await settle(23 * DAY);
    expect(mails()).toHaveLength(2);
    const pay = () => owner.pay(row!.reference, row!.amount);
    if (early) {
      expect((await pay()).status).toBe(200);
      await settle();
    }
    await settle(7 * DAY);
    expect(mails()).toHaveLength(early ? 2 : 3);
    expect((await pay()).status).toBe(200);
    const [current] = await db.select().from(p).where(eq(p.licenceId, licence.id));
    const expected = new Date(until);
    expected.setUTCFullYear(expected.getUTCFullYear() + 1);
    expect(current!.licence).toMatchObject({
      id: licence.id,
      machine: licence.machine,
      key: licence.key,
      maintenanceUntil: expected.toISOString().slice(0, 10),
    });
    expect(
      (
        await licenceStatus({
          licence: current!.licence,
          issuer: issuer.publicKey,
          machine: licence.machine,
          now: new Date(),
        })
      ).state,
    ).toBe("valid");
    expect(await renewalRows()).toHaveLength(1);
    expect(
      await db
        .select()
        .from(workflowRun)
        .where(and(eq(workflowRun.orgId, owner.orgId), eq(workflowRun.type, "renewal"))),
    ).toMatchObject([{ status: "completed" }]);
  },
  60000,
);
