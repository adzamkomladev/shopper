-- Registers that run in a browser. The server owns their basket; the sale takes the basket's id, so a charge whose
-- answer was lost is asked for again by the same reference and never sells twice.
ALTER TABLE device ADD COLUMN surface text NOT NULL DEFAULT 'desktop';
ALTER TABLE device ADD CONSTRAINT device_surface CHECK (surface IN ('desktop', 'browser'));

CREATE TABLE register_basket (
    id uuid PRIMARY KEY DEFAULT uuidv7(),
    org_id uuid NOT NULL REFERENCES org (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    device_id uuid NOT NULL,
    cashier_id uuid NOT NULL,
    revision integer NOT NULL DEFAULT 0,
    lines jsonb NOT NULL DEFAULT '[]',
    tenders jsonb NOT NULL DEFAULT '[]',
    sold_at timestamptz,
    CONSTRAINT register_basket_revision CHECK (revision >= 0),
    CONSTRAINT register_basket_device FOREIGN KEY (org_id, device_id) REFERENCES device (org_id, id),
    CONSTRAINT register_basket_cashier FOREIGN KEY (org_id, cashier_id) REFERENCES "user" (org_id, id)
);
CREATE UNIQUE INDEX register_basket_open ON register_basket (org_id, device_id, cashier_id) WHERE sold_at IS NULL;

-- A manager may change a price from the till; the server still checks the person's role when they do.
UPDATE permission SET till_allowed = true WHERE code = 'product.write';
