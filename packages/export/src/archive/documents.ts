import { sql } from "drizzle-orm";
import type { ShopperTransaction } from "@shopper/db-pg";

/** The same document register drives the dump and the destination's completeness check. */
export async function registeredDocuments(tx: ShopperTransaction, orgId: string) {
  const { rows } = await tx.execute<{ embedded: boolean; copies: boolean }>(sql`
    select to_regclass('public.archive_file') is not null as embedded,
      exists(select from pg_attribute where attrelid='public.asset'::regclass
        and attname='receipt_object' and not attisdropped) as copies`);
  const storage = rows[0]!;
  // Older databases have no separate replacement object. Their archives omit receipt PDFs.
  const receipts = storage.copies
    ? sql`union all
        select coalesce(a.receipt_object,a.key),a.size_bytes,a.verified_sha256,'receipts/'
        from asset a where a.org_id=${orgId} and a.purpose='sale_receipt' and a.verified_sha256 is not null
          and (exists(select from sale s where s.org_id=a.org_id and s.receipt_asset_id=a.id)
            or exists(select from online_order o where o.org_id=a.org_id and o.receipt_asset_id=a.id))`
    : sql``;
  const files = await tx.execute<{
    key: string;
    bytes: number;
    sha256: string;
    prefix: "fiscal/" | "receipts/";
  }>(sql`
    select key,bytes,sha256,'fiscal/' as prefix from fiscal_archive where org_id=${orgId}
    ${receipts}`);
  return { embedded: storage.embedded, files: files.rows };
}
