import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import { describeFile, importArchive, signManifest } from "@shopper/export";
import { verify } from "@shopper/core/licence";
import { jobHarness } from "../../support/export/job";
import { emptyDatabase, movedArchive } from "../../support/migration/archive";
import { upgrade } from "../../support/migration/v2upgrade";

test("export fails before signing when a registered fiscal bundle is missing", async () => {
  const h = await jobHarness();
  try {
    await upgrade(h.f.db);
    await h.f.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${h.f.ctx.orgId},${h.f.store.id},'2026-07-01T10:00:00Z','fiscal/missing',1,encode(sha256('signed'),'hex'),6)`);
    const result = await h.exportOrg();
    expect(result.error).toBeDefined();
    expect((await h.job(result.jobId)).status).toBe("failed");
    expect(await h.blobs.get(h.f.ctx.orgId, `exports/${result.jobId}/manifest.sig`)).toBeNull();
  } finally {
    await h.close();
  }
});

test("an import cannot restore staging content as a fiscal bundle", async () => {
  const source = await movedArchive(async (f, blobs) => {
    await upgrade(f.db);
    await f.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${f.ctx.orgId},${f.store.id},'2026-07-01T10:00:00Z','imports/unrelated',1,encode(sha256('signed'),'hex'),6)`);
    await blobs.put(f.ctx.orgId, "imports/unrelated", new TextEncoder().encode("signed"));
  });
  const destination = await emptyDatabase();
  try {
    await upgrade(destination.db);
    const bytes = new TextEncoder().encode("signed");
    const part = await describeFile("blobs/imports/unrelated", bytes);
    const manifest = { ...source.manifest, blobs: [part] };
    const signed = await signManifest(manifest, source.key.privateKey);
    expect(
      await verify(source.key.publicKey, new TextDecoder().decode(signed.json), signed.signature),
    ).toBe(true);
    await expect(
      importArchive(destination.db, source.context, {
        manifest,
        read: (path) => (path === part.path ? Promise.resolve(bytes) : source.read(path)),
        blobs: destination.blobs,
      }),
    ).rejects.toThrow();
    const result = await destination.db.execute(sql`select count(*)::int as count from archive_file
      where org_id=${source.context.orgId} and key='imports/unrelated'`);
    expect(result.rows[0]!.count).toBe(0);
  } finally {
    await source.close();
    await destination.close();
  }
});
