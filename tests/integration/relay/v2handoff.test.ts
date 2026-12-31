import { spawn, spawnSync } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createServer } from "node:net";
import { once } from "node:events";
import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import { v7 } from "uuid";
import { boxRelayPublisher } from "@shopper/adapters-box";
import { publishPending, relayProjection } from "@shopper/core/relay";
import { emptyDatabase } from "../../support/migration/archive";
import { db as cloudDb } from "../auth/setup";
import { enrol, relayCloud } from "./support";

test.skipIf(!process.env.SHOPPER_TEST_V2_BOX)(
  "v2 online settings feed the retained publisher and its signed relay projection",
  async () => {
    const binary = process.env.SHOPPER_TEST_V2_BOX;
    if (!binary) throw new Error("Set SHOPPER_TEST_V2_BOX to the isolated v2 box binary");
    const dir = await mkdtemp(join(tmpdir(), "v2-relay-"));
    const box = await emptyDatabase();
    const url = new URL(box.connectionString);
    const env = {
      HOME: dir,
      TMPDIR: dir,
      PATH: process.env.PATH ?? "/usr/bin:/bin",
      SHOPPER_DATABASE: `Host=${url.hostname};Port=${url.port};Username=${decodeURIComponent(url.username)};Password=${decodeURIComponent(url.password)};Database=${url.pathname.slice(1)}`,
      ASPNETCORE_ENVIRONMENT: "Production",
    };
    let processBox: ReturnType<typeof spawn> | undefined;
    try {
      const demo = spawnSync(binary, ["demo", "online"], { env, encoding: "utf8", timeout: 60000 });
      expect(demo.status, demo.stderr).toBe(0);
      const org = String((await box.db.execute(sql`select id from org limit 1`)).rows[0]!.id);
      const cloud = await relayCloud();
      const shop = await cloud.box({ org });
      await enrol(shop);
      const listener = createServer();
      listener.listen(0, "127.0.0.1");
      await once(listener, "listening");
      const port = (listener.address() as { port: number }).port;
      await new Promise<void>((resolve) => listener.close(() => resolve()));
      const base = `http://127.0.0.1:${port}`;
      processBox = spawn(binary, ["--urls", base], { env, stdio: "ignore" });
      for (let attempt = 0; attempt < 200; attempt++) {
        if (
          await fetch(`${base}/health`).then(
            (r) => r.ok,
            () => false,
          )
        )
          break;
        await new Promise((resolve) => setTimeout(resolve, 50));
      }
      const login = await fetch(`${base}/api/manage/login`, {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ email: "ama@makola.test", password: "makola-owner", shopCode: "" }),
      });
      expect(login.status).toBe(200);
      const token = ((await login.json()) as { token: string }).token;
      const headers = { "content-type": "application/json", "X-Shopper-Session": token };
      const view = (await (
        await fetch(`${base}/api/manage?section=online`, { headers })
      ).json()) as {
        rows: { id: string; version: string }[];
      };
      const row = view.rows[0]!;
      const edited = await fetch(`${base}/api/manage`, {
        method: "POST",
        headers,
        body: JSON.stringify({
          section: "online",
          action: "edit",
          requestId: v7(),
          id: row.id,
          version: row.version,
          values: { enabled: "yes", buffer: "21" },
        }),
      });
      expect(edited.status, await edited.text()).toBe(200);
      const before = await relayProjection(box.db, org);
      expect(before.products.length).toBeGreaterThan(0);
      expect(before.availability.length).toBeGreaterThan(0);
      expect(
        before.availability.every((item) =>
          item.branches.every((branch) => branch.available === 10000),
        ),
      ).toBe(true);
      await expect(
        publishPending(
          box.db,
          { orgId: org, appVersion: "test" },
          {
            send: async () => new Response("offline", { status: 503 }),
          },
        ),
      ).rejects.toThrow();
      const pending = await box.db.execute(
        sql`select count(*)::int as count from relay_published where org_id=${org}`,
      );
      expect(pending.rows[0]!.count).toBe(0);
      const paths: string[] = [];
      const publisher = boxRelayPublisher({
        withDatabase: (run) => run(box.db),
        appVersion: "test",
        send: (path, init) => {
          paths.push(path);
          return cloud.send(shop, path, init);
        },
      });
      await publisher.relaunch();
      await publisher.idle();
      expect(paths.some((path) => path.startsWith("/relay/publish"))).toBe(true);
      expect(await relayProjection(cloudDb, org)).toEqual(await relayProjection(box.db, org));
      const settings = await box.db.execute(
        sql`select online_orders,online_buffer from org where id=${org}`,
      );
      expect(settings.rows).toEqual([{ online_orders: true, online_buffer: 21000 }]);
    } finally {
      if (processBox && processBox.exitCode === null) {
        processBox.kill();
        await once(processBox, "exit");
      }
      await box.close();
      await rm(dir, { recursive: true, force: true });
    }
  },
  180_000,
);
