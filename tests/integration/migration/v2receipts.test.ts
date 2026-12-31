import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import {
  describeFile,
  importArchive,
  signManifest,
  verifyArchive,
  zipBytes,
} from "@shopper/export";
import { emptyDatabase, movedArchive } from "../../support/migration/archive";
import { upgrade } from "../../support/migration/v2upgrade";

test("an import refuses a registered fiscal bundle omitted from the signed archive", async () => {
  const source = await movedArchive(async (f) => {
    await upgrade(f.db);
    await f.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${f.ctx.orgId},${f.store.id},'2026-07-01T10:00:00Z','fiscal/missing',1,encode(sha256('signed'),'hex'),6)`);
  });
  const destination = await emptyDatabase();
  try {
    await upgrade(destination.db);
    expect(source.manifest.blobs).toEqual([]);
    await expect(
      importArchive(destination.db, source.context, {
        manifest: source.manifest,
        read: source.read,
        blobs: destination.blobs,
      }),
    ).rejects.toThrow();
    const result = await destination.db.execute(
      sql`select count(*)::int as count from org where id=${source.context.orgId}`,
    );
    expect(result.rows[0]!.count).toBe(0);
  } finally {
    await source.close();
    await destination.close();
  }
});

test.each([false, true])(
  "signed transfer preserves native sale receipt (replacement=%s)",
  async (replacement) => {
    const original = "receipts/original.pdf";
    const active = replacement ? "receipts/fiscal.pdf" : original;
    const content = new TextEncoder().encode(replacement ? "fiscal-pdf" : "original-pdf");
    const source = await movedArchive(async (f, blobs) => {
      await upgrade(f.db);
      await blobs.put(f.ctx.orgId, active, content);
      await f.db.execute(sql`with receipt as (
      insert into asset (org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,verified_sha256,receipt_object)
      values (${f.ctx.orgId},'sale_receipt','private','receipts',${original},'receipt.pdf','application/pdf',${content.length},
        encode(sha256(${content}),'hex'),encode(sha256(${content}),'hex'),${replacement ? active : null}) returning id
    ) update sale set receipt_asset_id=(select id from receipt) where org_id=${f.ctx.orgId} and local_id=${f.sale.localId}`);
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
      expect(source.manifest.blobs.map((part) => part.path)).toContain(`blobs/${active}`);
      await importArchive(destination.db, source.context, {
        manifest: source.manifest,
        read: source.read,
        blobs: destination.blobs,
      });
      expect(await destination.blobs.get(source.context.orgId, active)).toEqual(content);
    } finally {
      await source.close();
      await destination.close();
    }
  },
);

test("a refund credit note retains its stored PDF through an archive import", async () => {
  const source = await movedArchive(async (f) => {
    await upgrade(f.db);
    await f.db.execute(sql`with returned as (
      insert into refund (org_id,device_id,store_id,branch_id,cashier_id,session_id,original_sale_id,
        reason,tender_kind,gross,cash_rounding,total,app_version,device_time,occurred_at,payload,content_hash)
      select org_id,device_id,store_id,branch_id,cashier_id,session_id,id,
        'return','cash',0,0,0,app_version,device_time,occurred_at,'{}'::jsonb,'fixture'
      from sale where org_id=${f.ctx.orgId} and local_id=${f.sale.localId} returning id
    ) insert into credit_note_receipt (org_id,refund_id,pdf,sha256)
      select ${f.ctx.orgId},id,convert_to('credit-note','UTF8'),encode(sha256('credit-note'),'hex') from returned`);
  });
  const destination = await emptyDatabase();
  try {
    await upgrade(destination.db);
    expect(source.manifest.tables.credit_note_receipt?.rows).toBe(1);
    await importArchive(destination.db, source.context, {
      manifest: source.manifest,
      read: source.read,
      blobs: destination.blobs,
    });
    const result = await destination.db.execute(sql`select convert_from(pdf,'UTF8') as pdf,sha256
      from credit_note_receipt where org_id=${source.context.orgId}`);
    expect(result.rows).toEqual([
      {
        pdf: "credit-note",
        sha256: "79c0def5cb6197cca955f339fc6ab5d5028df775bc2ada05113c40bc4da6aa92",
      },
    ]);
  } finally {
    await source.close();
    await destination.close();
  }
});

test("an import refuses an upgraded linked native receipt omitted from the archive", async () => {
  const source = await movedArchive(async (f) => {
    await upgrade(f.db);
    await f.db.execute(sql`with receipt as (
      insert into asset (org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,verified_sha256,receipt_object)
      values (${f.ctx.orgId},'sale_receipt','private','receipts','receipts/original.pdf','receipt.pdf','application/pdf',6,
        encode(sha256('signed'),'hex'),encode(sha256('signed'),'hex'),'receipts/fiscal.pdf') returning id
    ) update sale set receipt_asset_id=(select id from receipt) where org_id=${f.ctx.orgId} and local_id=${f.sale.localId}`);
  });
  const destination = await emptyDatabase();
  try {
    await upgrade(destination.db);
    expect(source.manifest.blobs).toEqual([]);
    await expect(
      importArchive(destination.db, source.context, {
        manifest: source.manifest,
        read: source.read,
        blobs: destination.blobs,
      }),
    ).rejects.toThrow();
    const result = await destination.db.execute(
      sql`select count(*)::int as count from org where id=${source.context.orgId}`,
    );
    expect(result.rows[0]!.count).toBe(0);
  } finally {
    await source.close();
    await destination.close();
  }
});
