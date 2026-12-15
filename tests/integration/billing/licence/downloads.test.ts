import { test, expect } from "vite-plus/test";
import { buildInfo } from "@shopper/config";
import { buyer } from "../../../support/billing/licence";
import { and, eq } from "drizzle-orm";
import { auditLog } from "@shopper/db-pg";
import { boxBlobs } from "@shopper/adapters-box";
import { db } from "../../../support/onboarding/world";
import { fileBucket } from "../../../support/assets/buckets";
import { rustfs, seedRelease } from "../../../support/assets/rustfs";

const releases = fileBucket();

test("downloads require a paid Box account and point at the running release", async () => {
  const owner = await buyer();
  const path = "/billing/downloads";
  expect((await (await buyer("cloud")).call(path)).status).toBe(402);
  expect((await owner.call(path)).status).toBe(402);
  const row = await (await owner.open()).json();
  expect((await owner.call(path)).status).toBe(402);
  expect((await owner.pay(row.reference, row.amount)).status).toBe(200);
  expect((await owner.call(path)).status).toBe(503);
  const bucket = await releases;
  owner.options.blobs = (
    await boxBlobs(".shopper/test-blobs", {
      baseUrl: "https://shopper.test/blobs",
      secret: new Uint8Array(32),
      releaseObjectStorage: { ...rustfs, bucket },
    })
  ).blobs;
  await seedRelease(bucket, `v${buildInfo.version}/compose.yml`);
  const response = await owner.call(path);
  expect(response.status).toBe(200);
  const links = await response.json();
  const version = buildInfo.version;
  expect(links.installer).toContain(`/v${version}/shopper-box-installer-${version}.run`);
  expect(links.update).toContain(`/v${version}/shopper-box-update-${version}.tgz`);
  expect(links.image).toContain(`/v${version}/shopper-box-image-${version}.tar`);
  expect(links.compose).toContain(`/v${version}/compose.yml`);
  expect(links.init).toContain(`/v${version}/init.sh`);
  expect(links.env).toContain(`/v${version}/.env.example`);
  expect(links.till).toMatch(/^https:.*\.exe$/);
  expect(await (await fetch(links.compose)).text()).toBe("signed release");
  const grants = await db
    .select()
    .from(auditLog)
    .where(
      and(eq(auditLog.orgId, owner.orgId), eq(auditLog.command, "asset.release_download.issue")),
    );
  expect(grants).toHaveLength(6);
  for (const [name, link] of Object.entries<string>(links)) {
    if (name === "till") continue;
    const url = new URL(link);
    expect(url.searchParams.get("X-Amz-Expires")).toBe("900");
    expect(grants).toContainEqual(
      expect.objectContaining({
        actorId: expect.any(String),
        payload: { file: url.pathname.split("/").at(-1), version },
      }),
    );
  }
});
