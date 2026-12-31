-- Shift events have a compound business key. Archive paging also needs a UUID on each event.
ALTER TABLE browser_shift_event ADD COLUMN IF NOT EXISTS id uuid NOT NULL DEFAULT uuidv7();
CREATE UNIQUE INDEX IF NOT EXISTS browser_shift_event_id ON browser_shift_event (id);
