import { test, expect } from "vite-plus/test";
import { mkdtemp, writeFile, rm, readFile } from "node:fs/promises";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { boxLicence } from "@shopper/box";
import { serveRuntime } from "@shopper/api/runtime";
import { issueLicence } from "@shopper/core/licence";
import { activeBox, issuer, code } from "../../../support/billing/licence";

test("the box installs only a newer signed term from the cloud", async () => {
  const dir = await mkdtemp(join(tmpdir(), "checkin-"));
  try {
    const file = join(dir, "licence.json");
    const options = { SHOPPER_LICENCE_DIR: dir, SHOPPER_LICENCE_URL: "http://localhost" };
    const first = boxLicence(options, { issuer: issuer.publicKey })!;
    const { owner, licence } = await activeBox((await first.status()).request);
    const original = await issueLicence(issuer.privateKey, {
      ...licence,
      maintenanceUntil: "2020-01-01",
    });
    await writeFile(file, JSON.stringify(original));
    const box = boxLicence(options, {
      issuer: issuer.publicKey,
      fetch: (req) => serveRuntime(req, owner.options),
    })!;
    expect((await box.checkIn()).licence).toEqual(licence);
    expect(JSON.parse(await readFile(file, "utf8"))).toEqual(licence);
    const future = await issueLicence(issuer.privateKey, {
      ...licence,
      maintenanceUntil: "2099-01-01",
    });
    await writeFile(file, JSON.stringify(future));
    expect((await box.checkIn()).licence).toEqual(future);
    expect(
      (
        await owner.call(`/billing/licence/${licence.id}/moves`, {
          request: code("d".repeat(64), licence.key),
        })
      ).status,
    ).toBe(200);
    expect((await box.checkIn()).error).toBe("This licence was moved to another box.");
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
});
