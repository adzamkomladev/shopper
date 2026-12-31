-- Keep the acknowledgement in the same commit as the change. A retry of a delivery must not add stock twice.
CREATE TABLE IF NOT EXISTS management_request (
    id uuid NOT NULL,
    org_id uuid NOT NULL,
    actor_id uuid NOT NULL,
    digest text NOT NULL,
    url text,
    PRIMARY KEY (org_id, id)
);
