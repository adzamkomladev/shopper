-- A MoMo payment belongs to one sale. Without this, telling which payments are still free means reading every sale.
ALTER TABLE payment_intent ADD COLUMN sale_id TEXT;
UPDATE payment_intent SET sale_id = (
 SELECT l.id FROM local_sale l, json_each(l.payload, '$.tenders') t
 WHERE l.org_id = payment_intent.org_id AND json_extract(t.value, '$.reference') = payment_intent.reference
);
CREATE INDEX payment_intent_free ON payment_intent(org_id, cashier_id) WHERE sale_id IS NULL;
-- A return starts from the number printed on the receipt.
CREATE INDEX local_sale_receipt ON local_sale(org_id, json_extract(payload, '$.receiptNumber'));
