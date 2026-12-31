-- Unmarked runs belong to the previous engine until an explicit handover.
ALTER TABLE workflow_run ADD COLUMN IF NOT EXISTS engine text;
ALTER TABLE registration_workflow_run ADD COLUMN IF NOT EXISTS engine text;
