// Run like generate.ts, after it. Close a copy so the queued sale, open baskets and shift survive in till.db.
import { copyFileSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "vite-plus/test";
import { openTillDatabase } from "@shopper/adapters-box";
import { closeShift, declareShift } from "@shopper/core/till";
import { denominate } from "../support/till/close";

test("close the recorded trading day with a counted drawer", async () => {
  const fixtures = process.env.V2_FIXTURES!;
  const golden = JSON.parse(readFileSync(join(fixtures, "golden.json"), "utf8"));
  const folder = mkdtempSync(join(tmpdir(), "shopper-close-"));
  const file = join(folder, "register.sqlite");
  copyFileSync(join(fixtures, "till.db"), file);
  const local = openTillDatabase(file, golden.identity.databaseKey);
  try {
    const config = { ...golden.identity, appVersion: golden.sales[0].event.sale.appVersion };
    await declareShift(local, config, golden.session, {
      at: new Date("2026-10-15T17:30:00Z"),
      counts: denominate(3_000_000),
      card: 702_000,
      momo: 270_000,
    });
    const result = await closeShift(local, config, golden.session, {
      at: new Date("2026-10-15T18:00:00Z"),
    });
    writeFileSync(join(fixtures, "closing.json"), JSON.stringify(result, null, 2) + "\n");
  } finally {
    await local.close();
    rmSync(folder, { recursive: true });
  }
});
