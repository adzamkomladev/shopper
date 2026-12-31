import { join } from "node:path";
import { expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import { dumpOrg } from "@shopper/export";
import { exportFixture } from "../../support/export/org";
import { diskBlobs } from "../../support/migration/archive";
import { upgrade } from "../../support/migration/v2upgrade";

test("signed cloud to box handover carries v2 fiscal bytes and reconciles", async () => {
  const { cloudAndBox, toBox } = await import("../../support/migration/onprem");
  const h = await cloudAndBox();
  let remove: (() => Promise<void>) | undefined;
  try {
    await upgrade(h.f.db);
    await upgrade(h.b.db);
    await h.f.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${h.f.ctx.orgId},${h.f.store.id},'2026-07-01T10:00:00Z','fiscal/store/10.jsonl',1,
        encode(sha256('signed'),'hex'),6)`);
    await h.f.db.execute(sql`insert into archive_file (org_id,key,content,sha256,bytes)
      values (${h.f.ctx.orgId},'fiscal/store/10.jsonl',convert_to('signed','UTF8'),encode(sha256('signed'),'hex'),6)`);
    await h.blobs.put(h.f.ctx.orgId, "receipts/fiscal.pdf", new TextEncoder().encode("fiscal-pdf"));
    await h.f.db.execute(sql`with receipt as (
      insert into asset (org_id,purpose,visibility,bucket,key,file_name,content_type,size_bytes,sha256,verified_sha256,receipt_object)
      values (${h.f.ctx.orgId},'sale_receipt','private','receipts','receipts/original.pdf','receipt.pdf','application/pdf',10,
        encode(sha256('fiscal-pdf'),'hex'),encode(sha256('fiscal-pdf'),'hex'),'receipts/fiscal.pdf') returning id
    ) update sale set receipt_asset_id=(select id from receipt) where org_id=${h.f.ctx.orgId} and local_id=${h.f.sale.localId}`);
    const box = await toBox(h);
    remove = box.remove;
    expect(box.status).toBe(200);
    expect(box.report.ok).toBe(true);
    const result = await h.b.db
      .execute(sql`select convert_from(content,'UTF8') as content from archive_file
      where org_id=${h.f.ctx.orgId} and key='fiscal/store/10.jsonl'`);
    expect(result.rows).toEqual([{ content: "signed" }]);
    const { boxBlobs } = await import("@shopper/adapters-box");
    const storage = await boxBlobs(join(box.dir, "blobs"), {
      baseUrl: "http://127.0.0.1",
      secret: new Uint8Array(32).fill(4),
    });
    expect(await storage.blobs.get(h.f.ctx.orgId, "receipts/fiscal.pdf")).toEqual(
      new TextEncoder().encode("fiscal-pdf"),
    );
  } finally {
    await h.close();
    await remove?.();
  }
}, 120_000);

test("missing or mismatched v2 fiscal bytes are named, never sealed as the registered bundle", async () => {
  const f = await exportFixture();
  const storage = await diskBlobs();
  try {
    await upgrade(f.db);
    await f.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${f.ctx.orgId},${f.store.id},'2026-07-01T10:00:00Z','fiscal/missing',1,encode(sha256('signed'),'hex'),6),
        (${f.ctx.orgId},${f.store.id},'2026-07-01T11:00:00Z','fiscal/changed',1,encode(sha256('signed'),'hex'),6)`);
    await f.db.execute(sql`insert into archive_file (org_id,key,content,sha256,bytes)
      values (${f.ctx.orgId},'fiscal/changed',convert_to('wrong!','UTF8'),encode(sha256('wrong!'),'hex'),6)`);
    const dump = await dumpOrg(f.db, {
      orgId: f.ctx.orgId,
      blobs: storage.blobs,
      prefix: "exports/v2",
    });
    expect(dump.missingBlobs).toEqual(["fiscal/changed", "fiscal/missing"]);
    expect(dump.files.filter((file) => file.path.startsWith("blobs/fiscal/"))).toEqual([]);
  } finally {
    await f.close();
    await storage.remove();
  }
});

test("signed box to cloud return carries v2 fiscal bytes after an on-prem move", async () => {
  const { cloudAndBox, toBox, CLOUD } = await import("../../support/migration/onprem");
  const { boxBlobs, boxCloudMove } = await import("@shopper/adapters-box");
  const { generateKey, issueLicence, signedRequest } = await import("@shopper/core/licence");
  const { requestCloudMove } = await import("@shopper/export");
  const { v7 } = await import("uuid");
  const h = await cloudAndBox();
  let remove: (() => Promise<void>) | undefined;
  try {
    await upgrade(h.f.db);
    await upgrade(h.b.db);
    const box = await toBox(h);
    remove = box.remove;
    expect(box.report.ok).toBe(true);
    await h.b.db
      .execute(sql`insert into fiscal_archive (org_id,store_id,hour,key,doc_count,sha256,bytes)
      values (${h.f.ctx.orgId},${h.f.store.id},'2026-07-01T10:00:00Z','fiscal/store/10.jsonl',1,
        encode(sha256('signed'),'hex'),6)`);
    await h.b.db.execute(sql`insert into archive_file (org_id,key,content,sha256,bytes)
      values (${h.f.ctx.orgId},'fiscal/store/10.jsonl',convert_to('signed','UTF8'),encode(sha256('signed'),'hex'),6)`);
    const key = await generateKey();
    const identity = {
      key: key.privateKey,
      licence: await issueLicence(h.issuer.privateKey, {
        id: v7(),
        org: h.f.ctx.orgId,
        site: "Accra",
        machine: "0".repeat(64),
        key: key.publicKey,
        terminals: 5,
        issuedAt: new Date().toISOString(),
        maintenanceUntil: "2027-11-17",
      }),
    };
    const storage = await boxBlobs(join(box.dir, "blobs"), {
      baseUrl: "http://127.0.0.1",
      secret: new Uint8Array(32).fill(4),
    });
    const move = boxCloudMove({
      database: h.b.db,
      blobs: storage.blobs,
      cloud: async (url, init) => h.cloud.fetch(await signedRequest(identity, url, init)),
    });
    await requestCloudMove(h.b.db, { ...h.f.ctx, actorId: h.f.userId }, move.launcher, {
      cloudUrl: `${CLOUD}/`,
    });
    await move.launcher.idle?.();
    await h.imported();
    const status = await h.b.db.execute(
      sql`select status,error from cloud_move where org_id=${h.f.ctx.orgId}`,
    );
    expect(status.rows).toEqual([{ status: "moved", error: null }]);
    const bytes = await h.f.db
      .execute(sql`select convert_from(content,'UTF8') as content from archive_file
      where org_id=${h.f.ctx.orgId} and key='fiscal/store/10.jsonl'`);
    expect(bytes.rows).toEqual([{ content: "signed" }]);
  } finally {
    await h.close();
    await remove?.();
  }
}, 120_000);
