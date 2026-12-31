-- An earlier build kept the SDC's marks as they came and read past them. Each goes on the paper it signs, once.
-- First the PDFs those papers had: they are drawn again before they are next sent.
UPDATE receipt_output SET pdf_stale = 1, next_upload_at = NULL WHERE pdf IS NOT NULL AND sale_id IN (
 SELECT s.id FROM reference r CROSS JOIN local_sale s ON s.id = json_extract(r.payload, '$.saleId') AND s.org_id = r.org_id
 WHERE r.entity = 'fiscal-doc' AND json_valid(s.receipt) AND json_extract(s.receipt, '$.fiscal.signature') IS NULL
);
UPDATE local_sale SET receipt = json_set(local_sale.receipt, '$.fiscal', json(r.payload)) FROM reference r
WHERE r.entity = 'fiscal-doc' AND r.org_id = local_sale.org_id AND local_sale.id = json_extract(r.payload, '$.saleId')
 AND json_valid(local_sale.receipt) AND json_extract(local_sale.receipt, '$.fiscal.signature') IS NULL;
UPDATE refund SET receipt = json_set(refund.receipt, '$.fiscal', json(r.payload)) FROM reference r
WHERE r.entity = 'fiscal-doc' AND r.org_id = refund.org_id AND refund.id = json_extract(r.payload, '$.refundId')
 AND json_valid(refund.receipt) AND json_extract(refund.receipt, '$.fiscal.signature') IS NULL;
