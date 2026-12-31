-- A zero movement can mean either a matching count or an item skipped on restore.
-- Keep the distinction on the document so a lost response can be replayed exactly.
ALTER TABLE stock_document ADD COLUMN IF NOT EXISTS skipped_product_ids uuid[] NOT NULL DEFAULT '{}';
