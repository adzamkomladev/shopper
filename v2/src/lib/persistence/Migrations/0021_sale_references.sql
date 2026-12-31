-- Keep replaced inputs for a till that has already sold but has not uploaded yet.
CREATE TABLE IF NOT EXISTS sale_reference_history (
    org_id uuid NOT NULL,
    id uuid NOT NULL,
    kind text NOT NULL,
    lookup text NOT NULL,
    ended_at timestamptz NOT NULL DEFAULT statement_timestamp(),
    previous text NOT NULL,
    PRIMARY KEY (org_id, id)
);
CREATE INDEX IF NOT EXISTS sale_reference_at
    ON sale_reference_history (org_id, kind, lookup, ended_at, id);
