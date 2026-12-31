-- An unanswered return may already have reached the provider before the box was restored.
ALTER TABLE refund_attempt ADD COLUMN restored INTEGER NOT NULL DEFAULT 0;
