-- A credit note belongs to its refund. Several notes can return parts of the same sale.
CREATE TABLE IF NOT EXISTS credit_note_receipt (
    id uuid PRIMARY KEY DEFAULT uuidv7(),
    org_id uuid NOT NULL,
    refund_id uuid NOT NULL,
    pdf bytea NOT NULL,
    sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    UNIQUE (org_id, refund_id),
    FOREIGN KEY (org_id, refund_id) REFERENCES refund (org_id, id)
);
