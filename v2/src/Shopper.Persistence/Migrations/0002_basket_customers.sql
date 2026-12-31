-- A browser register's basket can belong to a customer, and be put aside while the next person is served.
ALTER TABLE register_basket ADD COLUMN customer_id uuid;
ALTER TABLE register_basket ADD COLUMN held_at timestamptz;
ALTER TABLE register_basket ADD COLUMN held_name text;
ALTER TABLE register_basket ADD CONSTRAINT register_basket_customer
    FOREIGN KEY (org_id, customer_id) REFERENCES customer (org_id, id);
DROP INDEX register_basket_open;
CREATE UNIQUE INDEX register_basket_open ON register_basket (org_id, device_id, cashier_id)
    WHERE sold_at IS NULL AND held_at IS NULL;
CREATE INDEX register_basket_held ON register_basket (org_id, device_id, cashier_id)
    WHERE sold_at IS NULL AND held_at IS NOT NULL;
