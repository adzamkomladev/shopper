// Produces the files in this folder from v1's own code, so v2 is checked against what v1 really writes:
//   golden.json      the golden trading day: every event, content hash, receipt, tender, journal and fiscal document
//   server.sql.gz    v1's PostgreSQL database after that day
//   till.db          the encrypted till file: 19 sales uploaded, one still queued, a held and an open basket, an open shift
// Run from the v1 repository root (it uses v1's test fixtures), with a PostgreSQL 18 to use:
//   cp v2/tests/fixtures/v1/generate.ts tests/integration/v2fixture.test.ts
//   TEST_DATABASE_URL=... V2_FIXTURES=$PWD/v2/tests/fixtures/v1 vp test --run tests/integration/v2fixture.test.ts
import { rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { asc, eq, sql } from "drizzle-orm";
import { v7 } from "uuid";
import { expect, test } from "vite-plus/test";
import { openTillDatabase } from "@shopper/adapters-box";
import { verifyChain, type AuditEntry } from "@shopper/audit";
import { saleContentHash } from "../../packages/core/src/sales/hash";
import { addToDraft, holdDraftSale, provisionTillReference, readDraft } from "@shopper/core/till";
import { auditLog, fiscalDoc, journalEntry, journalLine, ledgerAccount, sale } from "@shopper/db-pg";
import { localSale, outbox, tillAudit, tillState } from "@shopper/db-sqlite";
import { createQueueStorage } from "../../packages/sync/src/push/storage";
import { createReceiptStorage } from "../../packages/sync/src/receipts";
import { goldenReferences, products } from "../fixtures/sales/golden/references";
import { tradingDay } from "../fixtures/sales/golden/day";
import { at, goldenWorld } from "../support/sales/golden/setup";
import { ringGolden, runGolden } from "../support/sales/golden/run";
import { insertOpenShift } from "../support/till/shifts";
import { api, databaseConnectionString, deviceToken, syncProtocol } from "../support/till/server";
import { syncHeaders } from "../support/till/requests";

const out = process.env.V2_FIXTURES!;
export const key = "ab".repeat(32); // A test key for a made-up shop, not a secret.

test("write the v1 fixtures", async () => {
  const memory = await goldenWorld();
  const file = join(out, "till.db");
  rmSync(file, { force: true });
  const local = openTillDatabase(file, key);
  const world = { ...memory, local };
  await provisionTillReference(local, world.command, goldenReferences);
  await insertOpenShift(local, {
    ...world.scope,
    storeId: world.config.storeId,
    openedBy: world.session.userId,
    openedSessionId: world.session.id,
  });
  const push = {
    database: local,
    now: () => at.valueOf(),
    config: { ...world.config, protocol: syncProtocol, upstream: "http://unused", deviceToken },
  };
  const handshake = await api.request("/sync/handshake", {
    method: "POST",
    headers: syncHeaders(),
    body: JSON.stringify({ requestId: v7(), appVersion: "golden", protocol: syncProtocol, receiptLastUsed: 0 }),
  });
  expect(handshake.status).toBe(200);
  await createReceiptStorage(push as never).save(((await handshake.json()) as { receipts: unknown }).receipts);

  const sales = [];
  for (const scenario of tradingDay) {
    const last = scenario === tradingDay.at(-1);
    const snapshot = last ? (await ringGolden(world, scenario))!.sale : await runGolden(world, scenario);
    if (!snapshot) continue;
    const [saved] = await world.db.select().from(sale).where(eq(sale.id, snapshot.id));
    if (saved)
      await createQueueStorage(push as never).change([
        {
          localId: snapshot.id,
          sequence: String(saved.storeSequence),
          occurredAt: saved.occurredAt.toISOString(),
        },
      ]);
    const [entry] = await world.db.select().from(journalEntry).where(eq(journalEntry.sourceId, snapshot.id));
    const journal = await world.db
      .select({ account: ledgerAccount.systemKey, amount: journalLine.amount })
      .from(journalLine)
      .innerJoin(ledgerAccount, eq(ledgerAccount.id, journalLine.accountId))
      .where(entry ? eq(journalLine.entryId, entry.id) : sql`false`);
    const [fiscal] = await world.db.select().from(fiscalDoc).where(eq(fiscalDoc.saleId, snapshot.id));
    const [held] = await local.read((tx) => tx.select().from(localSale).where(eq(localSale.id, snapshot.id)));
    sales.push({
      name: scenario.name,
      rounding: scenario.rounding ?? "10p",
      event: { v: 7, type: "sale.recorded", sale: snapshot },
      contentHash: await saleContentHash(snapshot),
      tillReceipt: held!.receipt,
      serverReceipt: saved?.receipt ?? null,
      journal,
      fiscal: fiscal?.payload ?? null,
    });
  }
  await addToDraft(local, world.command, {
    scope: world.scope,
    at,
    expectedRevision: 0,
    productId: products.zero.id,
    quantityThousandths: 3000,
  });
  let view = await readDraft(local, world.scope, { at });
  await holdDraftSale(local, world.command, {
    scope: world.scope,
    at,
    expectedRevision: view.draft!.revision,
    name: "Auntie Esi",
  });
  await addToDraft(local, world.command, {
    scope: world.scope,
    at,
    expectedRevision: 0,
    productId: products.standard.id,
    quantityThousandths: 2000,
  });
  await local.transaction((tx) =>
    tx.update(tillState).set({ pullCursor: "20", pullInitialized: true, referenceVersion: 6 }),
  );
  view = await readDraft(local, world.scope, { at });
  const chain = (await world.db
    .select()
    .from(auditLog)
    .where(eq(auditLog.orgId, world.scope.orgId))
    .orderBy(asc(auditLog.chainSeq))) as AuditEntry[];
  expect(await verifyChain(chain)).toMatchObject({ valid: true });
  const tillChain = await local.read((tx) => tx.select().from(tillAudit).orderBy(asc(tillAudit.chainSeq)));
  expect(await local.read((tx) => tx.select().from(outbox))).toHaveLength(1);
  const [state] = await local.read((tx) => tx.select().from(tillState));
  writeFileSync(
    join(out, "golden.json"),
    JSON.stringify(
      {
        at: at.toISOString(),
        identity: { ...world.scope, storeId: world.config.storeId, deviceToken, databaseKey: key },
        session: world.session,
        references: goldenReferences,
        scenarios: tradingDay,
        sales,
        till: { state, openRevision: view.draft!.revision, auditHead: tillChain.at(-1)!.hash, auditCount: tillChain.length },
        audit: { head: chain.at(-1)!.hash, count: chain.length, sample: chain.slice(-3) },
      },
      null,
      1,
    ),
  );
  await local.close();
  const { execFileSync } = await import("node:child_process");
  const database = new URL(databaseConnectionString()).pathname.slice(1);
  const dump = execFileSync(
    "docker",
    ["exec", process.env.V2_POSTGRES!, "pg_dump", "-U", "postgres", "--no-owner", "--no-privileges", "--rows-per-insert=200", database],
    { maxBuffer: 1 << 28 },
  );
  const { gzipSync } = await import("node:zlib");
  const script = dump.toString().replace(/^\\.*$/gm, ""); // psql commands are not SQL
  writeFileSync(join(out, "server.sql.gz"), gzipSync(script, { level: 9 }));
});
