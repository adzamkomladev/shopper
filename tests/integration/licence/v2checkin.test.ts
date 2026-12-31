import { execFile } from "node:child_process";
import { cp, readFile } from "node:fs/promises";
import { join } from "node:path";
import { promisify } from "node:util";
import { expect, test } from "vite-plus/test";
import { licenceStatus } from "@shopper/core/licence";
import { v2LicenceHost } from "../../support/licence/v2host";

const ready =
  process.env.SHOPPER_TEST_V2_BOX &&
  process.env.SHOPPER_TEST_LICENCE_FIXTURE &&
  process.env.SHOPPER_TEST_ISSUER_FILE &&
  process.env.SHOPPER_TEST_ISSUER_PUBLIC;
test.skipIf(!ready)(
  "the installed v2 CLI checks in with a local issuer without a client database",
  async () => {
    const binary = process.env.SHOPPER_TEST_V2_BOX!;
    const issuer = await readFile(process.env.SHOPPER_TEST_ISSUER_FILE!, "utf8");
    const server = await v2LicenceHost(issuer);
    const fixture = join(server.dir, "licence");
    await cp(process.env.SHOPPER_TEST_LICENCE_FIXTURE!, fixture, { recursive: true });
    try {
      const result = await promisify(execFile)(binary, ["licence", "check-in"], {
        timeout: 30000,
        env: {
          ...server.env,
          SHOPPER_DATABASE:
            "Host=127.0.0.1;Port=1;Database=unavailable;Username=none;Password=none",
          SHOPPER_LICENCE_DIR: fixture,
          SHOPPER_MACHINE_ID_FILE: join(fixture, "machine-id"),
          SHOPPER_LICENCE_URL: server.base,
        },
      });
      expect(result.stdout.trim()).toBe("Box active · 1 register");
      const licence = JSON.parse(await readFile(join(fixture, "licence.json"), "utf8"));
      const confirmation = JSON.parse(await readFile(join(fixture, "confirmation.json"), "utf8"));
      const status = await licenceStatus({
        issuer: process.env.SHOPPER_TEST_ISSUER_PUBLIC!,
        machine: licence.machine,
        licence,
        confirmation,
        now: new Date(),
      });
      expect(status.state).toBe("valid");
      expect(confirmation.licence).toBe(licence.id);
    } finally {
      await server.close();
    }
  },
  120_000,
);
