import { readFile, readdir } from "node:fs/promises";
import { sql } from "drizzle-orm";
import type { exportFixture } from "../export/org";

export async function upgrade(db: Awaited<ReturnType<typeof exportFixture>>["db"]) {
  const dir = new URL("../../../v2/src/Shopper.Persistence/Migrations/", import.meta.url);
  for (const name of (await readdir(dir))
    .filter((name) => name.endsWith(".sql") && !name.startsWith("0000"))
    .sort()) {
    await db.execute(sql.raw(await readFile(new URL(name, dir), "utf8")));
  }
}
