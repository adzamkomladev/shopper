ALTER TABLE till_state ADD COLUMN audit_uploaded_seq INTEGER NOT NULL DEFAULT 0;
ALTER TABLE till_state ADD COLUMN audit_blocked_code TEXT;
ALTER TABLE till_state ADD COLUMN audit_blocked_reason TEXT;
