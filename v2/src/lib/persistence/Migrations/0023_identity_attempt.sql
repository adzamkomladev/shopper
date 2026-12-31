-- Losing the reply to a failed code check must not consume another attempt on retry.
ALTER TABLE management_request ADD COLUMN IF NOT EXISTS code_rejected boolean NOT NULL DEFAULT false;
