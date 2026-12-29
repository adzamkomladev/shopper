-- A browser register has no local profile. Keep the PDF issued at checkout beside the sale.
CREATE TABLE IF NOT EXISTS browser_receipt (
    org_id uuid NOT NULL,
    sale_id uuid NOT NULL,
    pdf bytea NOT NULL,
    sha256 text NOT NULL CHECK (sha256 ~ '^[0-9a-f]{64}$'),
    PRIMARY KEY (org_id, sale_id),
    FOREIGN KEY (org_id, sale_id) REFERENCES sale (org_id, id)
);
