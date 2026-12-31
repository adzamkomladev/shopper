CREATE TABLE till_staff (
 org_id TEXT NOT NULL, user_id TEXT NOT NULL, email TEXT NOT NULL, name TEXT NOT NULL, verifier TEXT NOT NULL,
 attempts INTEGER NOT NULL DEFAULT 0, locked_until INTEGER, verified_at TEXT NOT NULL, last_session_id TEXT,
 PRIMARY KEY(org_id,user_id), UNIQUE(org_id,email)
);
