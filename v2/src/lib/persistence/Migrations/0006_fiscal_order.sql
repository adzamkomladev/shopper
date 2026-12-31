-- A store's fiscal documents go to the revenue authority in the order they were recorded, one at a time. The number is
-- given while the shop's command lock is held; created_at is the transaction's start and can run backwards.
ALTER TABLE fiscal_doc ADD COLUMN IF NOT EXISTS seq bigint;
UPDATE fiscal_doc d SET seq = o.seq
FROM (SELECT id, row_number() OVER (PARTITION BY org_id, store_id ORDER BY created_at, id) AS seq FROM fiscal_doc) o WHERE o.id = d.id AND d.seq IS NULL;
ALTER TABLE fiscal_doc ALTER COLUMN seq SET NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS fiscal_doc_position ON fiscal_doc (org_id, store_id, seq);

-- v1 could leave several half sent. The oldest stays first in line; asking again about the others returns their first answer.
UPDATE fiscal_doc d SET status = 'pending' WHERE status = 'submitted' AND EXISTS (
    SELECT FROM fiscal_doc e
    WHERE e.org_id = d.org_id AND e.store_id = d.store_id AND e.status = 'submitted' AND e.seq < d.seq
);
CREATE UNIQUE INDEX IF NOT EXISTS fiscal_doc_active ON fiscal_doc (org_id, store_id) WHERE status = 'submitted';
CREATE INDEX IF NOT EXISTS fiscal_doc_waiting ON fiscal_doc (org_id, store_id, seq) WHERE status IN ('pending', 'submitted');
