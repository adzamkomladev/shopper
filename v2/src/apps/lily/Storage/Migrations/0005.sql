CREATE TABLE till_approver (
 org_id TEXT NOT NULL, user_id TEXT NOT NULL, name TEXT NOT NULL, pin_hash TEXT NOT NULL, permissions TEXT NOT NULL,
 attempts INTEGER NOT NULL DEFAULT 0, locked_until INTEGER, refreshed_at TEXT NOT NULL,
 PRIMARY KEY(org_id,user_id)
);
