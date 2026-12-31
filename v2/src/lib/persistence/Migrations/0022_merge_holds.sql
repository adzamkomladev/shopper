-- A merge retires expired holds without cancelling a sale already completed on an offline till.
ALTER TABLE account_hold ADD COLUMN IF NOT EXISTS released_by_merge boolean NOT NULL DEFAULT false;
