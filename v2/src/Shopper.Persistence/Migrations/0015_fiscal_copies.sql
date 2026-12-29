-- Keep the v1 asset identity and sale link. A replacement PDF is private until the till confirms it.
ALTER TABLE asset ADD COLUMN IF NOT EXISTS receipt_object text;
ALTER TABLE asset ADD COLUMN IF NOT EXISTS pending_sha256 text;
ALTER TABLE asset ADD COLUMN IF NOT EXISTS pending_size integer;
