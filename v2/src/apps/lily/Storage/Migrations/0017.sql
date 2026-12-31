-- A refund the server was sent, whose answer has not come. It is sent again as it was, never made anew.
CREATE TABLE refund_attempt (
 id TEXT PRIMARY KEY NOT NULL, org_id TEXT NOT NULL, device_id TEXT NOT NULL, original_sale_id TEXT NOT NULL,
 payload TEXT NOT NULL, created_at TEXT NOT NULL,
 UNIQUE(org_id,original_sale_id)
);
-- Refused by a box that could not take these yet. This one can.
UPDATE outbox SET blocked_reason = NULL WHERE blocked_reason LIKE 'NOT_SUPPORTED_YET%';
UPDATE refund SET blocked_code = NULL, blocked_reason = NULL, next_attempt_at = NULL WHERE blocked_code = 'NOT_SUPPORTED_YET';
