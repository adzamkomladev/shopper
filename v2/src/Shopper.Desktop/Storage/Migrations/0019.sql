-- v1 parses till_setting.payload strictly. The scale and monitor belong to the same settings revision.
CREATE TABLE IF NOT EXISTS till_peripheral (
 org_id TEXT NOT NULL, device_id TEXT NOT NULL, revision INTEGER NOT NULL,
 scale_path TEXT, scale_speed INTEGER, customer_screen INTEGER NOT NULL,
 PRIMARY KEY (org_id, device_id)
);
