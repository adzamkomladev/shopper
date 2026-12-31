import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import {
  describeFile,
  dumpOrg,
  importArchive,
  reconciliationReport,
  signManifest,
  verifyArchive,
  zipBytes,
} from "@shopper/export";
import { exportFixture } from "../../support/export/org";
import { diskBlobs, emptyDatabase, movedArchive } from "../../support/migration/archive";
import { upgrade } from "../../support/migration/v2upgrade";

test("a v1 archive carries v2 browser receipts and sale reference history", async () => {
  const f = await exportFixture();
  const storage = await diskBlobs();
  try {
    await upgrade(f.db);
    await f.db.execute(sql`insert into browser_receipt (org_id,sale_id,pdf,sha256)
      values (${f.ctx.orgId},(select id from sale where org_id=${f.ctx.orgId} limit 1),decode('0102','hex'),${"a".repeat(64)})`);
    await f.db.execute(sql`insert into sale_reference_history (org_id,id,kind,lookup,previous)
      values (${f.ctx.orgId},uuidv7(),'barcode','123','old')`);
    const dump = await dumpOrg(f.db, {
      orgId: f.ctx.orgId,
      blobs: storage.blobs,
      prefix: "exports/v2",
    });
    expect(dump.files.map((file) => file.path)).toEqual(
      expect.arrayContaining([
        "tables/browser_receipt/0001.ndjson",
        "tables/sale_reference_history/0001.ndjson",
      ]),
    );
  } finally {
    await f.close();
    await storage.remove();
  }
});

test("v1 archives omit v2 staged archive files", async () => {
  const f = await exportFixture();
  const storage = await diskBlobs();
  try {
    await upgrade(f.db);
    await f.db.execute(sql`insert into archive_file (org_id,key,content,sha256,bytes)
      values (${f.ctx.orgId},'imports/staged',convert_to('private staging','UTF8'),encode(sha256('private staging'),'hex'),15)`);
    const dump = await dumpOrg(f.db, {
      orgId: f.ctx.orgId,
      blobs: storage.blobs,
      prefix: "exports/v2",
    });
    expect(dump.files.map((file) => file.path)).not.toContain("tables/archive_file/0001.ndjson");
  } finally {
    await f.close();
    await storage.remove();
  }
});

test.each(["cloud to box", "box to cloud"])(
  "%s preserves v2 rows through v1 archive import",
  async () => {
    const source = await movedArchive(async (f) => {
      await upgrade(f.db);
      await f.db.execute(sql`insert into browser_receipt (org_id,sale_id,pdf,sha256)
      values (${f.ctx.orgId},(select id from sale where org_id=${f.ctx.orgId} limit 1),decode('0102','hex'),${"a".repeat(64)})`);
      await f.db.execute(sql`insert into sale_reference_history (org_id,id,kind,lookup,previous)
      values (${f.ctx.orgId},uuidv7(),'barcode','123','old')`);
    });
    const destination = await emptyDatabase();
    try {
      await upgrade(destination.db);
      const signed = await signManifest(source.manifest, source.key.privateKey);
      const contents = [
        { path: "manifest.json", bytes: signed.json },
        { path: "manifest.sig", bytes: new TextEncoder().encode(signed.signature) },
        ...(await Promise.all(
          source.files.map(async (file) => ({
            path: file.path,
            bytes: (await source.read(file.path))!,
          })),
        )),
      ];
      const archive = await zipBytes(
        await Promise.all(
          contents.map(async (file) => ({
            ...(await describeFile(file.path, file.bytes)),
            read: async () => file.bytes,
          })),
        ),
      );
      expect(await verifyArchive(archive)).toMatchObject({
        ok: true,
        publicKey: source.key.publicKey,
      });
      await importArchive(destination.db, source.context, {
        manifest: source.manifest,
        read: source.read,
        blobs: destination.blobs,
      });
      const before = await reconciliationReport(source.f.db, source.context.orgId);
      const after = await reconciliationReport(destination.db, source.context.orgId);
      for (const table of ["browser_receipt", "sale_reference_history", "sale", "journal_line"]) {
        expect(after.tables[table]).toEqual(before.tables[table]);
      }
      expect(after.days).toEqual(before.days);
    } finally {
      await source.close();
      await destination.close();
    }
  },
);

test("v1 transfer carries a v2 fiscal bundle from archive_file into destination archive_file", async () => {
  const source = await movedArchive(async (f) => {
    await upgrade(f.db);
    await f.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${f.ctx.orgId},${f.store.id},'2026-07-01T10:00:00Z','fiscal/store/10.jsonl',1,
        encode(sha256('signed'),'hex'),6)`);
    await f.db.execute(sql`insert into archive_file (org_id,key,content,sha256,bytes)
      values (${f.ctx.orgId},'fiscal/store/10.jsonl',convert_to('signed','UTF8'),encode(sha256('signed'),'hex'),6)`);
  });
  const destination = await emptyDatabase();
  try {
    await upgrade(destination.db);
    expect(source.manifest.blobs.map((file) => file.path)).toContain("blobs/fiscal/store/10.jsonl");
    await importArchive(destination.db, source.context, {
      manifest: source.manifest,
      read: source.read,
      blobs: destination.blobs,
    });
    const result = await destination.db
      .execute(sql`select convert_from(content,'UTF8') as content,sha256,bytes
      from archive_file where org_id=${source.context.orgId} and key='fiscal/store/10.jsonl'`);
    expect(result.rows).toEqual([
      {
        content: "signed",
        sha256: "4a3cdfae6f291c8f544daea5b72905cf9e74c1ed427d831ad0d7ca00c73c794d",
        bytes: 6,
      },
    ]);
  } finally {
    await source.close();
    await destination.close();
  }
});
