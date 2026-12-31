-- Keep the actual attachment produced at payment. A later view never rebuilds an invoice.
CREATE TABLE IF NOT EXISTS order_receipt (
    org_id uuid NOT NULL,
    order_id uuid NOT NULL,
    pdf bytea NOT NULL,
    sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (org_id, order_id),
    FOREIGN KEY (org_id, order_id) REFERENCES online_order (org_id, id)
);
