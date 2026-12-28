ALTER TABLE sale_draft_line ADD COLUMN override_price INTEGER;
ALTER TABLE sale_draft_line ADD COLUMN override_approver_id TEXT;
ALTER TABLE sale_draft_line ADD COLUMN override_reason TEXT;
