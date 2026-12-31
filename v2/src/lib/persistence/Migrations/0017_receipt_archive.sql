-- Archive readers page all tenant rows by their stable UUID. Keep the sale and order references unique too.
ALTER TABLE browser_receipt ADD COLUMN IF NOT EXISTS id uuid NOT NULL DEFAULT uuidv7();
CREATE UNIQUE INDEX IF NOT EXISTS browser_receipt_id ON browser_receipt (id);
ALTER TABLE order_receipt ADD COLUMN IF NOT EXISTS id uuid NOT NULL DEFAULT uuidv7();
CREATE UNIQUE INDEX IF NOT EXISTS order_receipt_id ON order_receipt (id);
