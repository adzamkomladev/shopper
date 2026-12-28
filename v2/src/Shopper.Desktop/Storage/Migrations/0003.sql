CREATE TABLE stock_document (
 id TEXT PRIMARY KEY NOT NULL, org_id TEXT NOT NULL, device_id TEXT NOT NULL,
 kind TEXT NOT NULL CHECK(kind IN ('count','receipt')), payload TEXT NOT NULL, session_id TEXT NOT NULL,
 created_at TEXT NOT NULL, attempts INTEGER NOT NULL DEFAULT 0, next_attempt_at INTEGER,
 blocked_code TEXT, blocked_reason TEXT, accepted_at TEXT, result TEXT
);
