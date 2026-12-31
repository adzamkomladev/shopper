-- The shift a browser register has open. Closing one writes its Z to shift, shift_tender and shift_movement, where every
-- till's closed shifts are kept; those need a close to exist, so what happens before it lives here.
CREATE TABLE browser_shift (
    id uuid PRIMARY KEY DEFAULT uuidv7(),
    org_id uuid NOT NULL REFERENCES org (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    device_id uuid NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    status text NOT NULL DEFAULT 'open',
    opened_at timestamptz NOT NULL,
    opened_by uuid NOT NULL,
    session_id uuid NOT NULL,
    float bigint NOT NULL,
    declaration jsonb,
    variance_threshold bigint,
    CONSTRAINT browser_shift_org_id UNIQUE (org_id, id),
    CONSTRAINT browser_shift_float CHECK (float >= 0),
    CONSTRAINT browser_shift_status CHECK (status IN ('open', 'declared', 'closed')),
    CONSTRAINT browser_shift_declared CHECK (
        (status = 'open') = (declaration IS NULL) AND (status = 'open') = (variance_threshold IS NULL)
    ),
    CONSTRAINT browser_shift_device FOREIGN KEY (org_id, device_id) REFERENCES device (org_id, id),
    CONSTRAINT browser_shift_store FOREIGN KEY (org_id, store_id) REFERENCES store (org_id, id),
    CONSTRAINT browser_shift_branch FOREIGN KEY (org_id, branch_id) REFERENCES branch (org_id, id),
    CONSTRAINT browser_shift_opener FOREIGN KEY (org_id, opened_by) REFERENCES "user" (org_id, id),
    CONSTRAINT browser_shift_session FOREIGN KEY (org_id, session_id) REFERENCES cashier_session (org_id, id)
);
CREATE INDEX browser_shift_register ON browser_shift (org_id, device_id);
CREATE UNIQUE INDEX browser_shift_current ON browser_shift (org_id, device_id) WHERE status <> 'closed';

-- Each sale, refund and account payment is in exactly one shift, linked in the transaction that recorded it.
CREATE TABLE browser_shift_event (
    org_id uuid NOT NULL REFERENCES org (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    shift_id uuid NOT NULL,
    kind text NOT NULL,
    event_id uuid NOT NULL,
    PRIMARY KEY (org_id, kind, event_id),
    CONSTRAINT browser_shift_event_kind CHECK (kind IN ('sale', 'refund', 'payment')),
    CONSTRAINT browser_shift_event_shift FOREIGN KEY (org_id, shift_id) REFERENCES browser_shift (org_id, id)
);
CREATE INDEX browser_shift_event_of ON browser_shift_event (org_id, shift_id, kind);

CREATE TABLE browser_shift_movement (
    id uuid PRIMARY KEY,
    org_id uuid NOT NULL REFERENCES org (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    shift_id uuid NOT NULL,
    kind text NOT NULL,
    amount bigint NOT NULL,
    reason text,
    actor_id uuid NOT NULL,
    at timestamptz NOT NULL,
    CONSTRAINT browser_shift_movement_kind CHECK (
        (kind = 'drop' AND amount > 0) OR (kind = 'no_sale' AND amount = 0 AND reason IS NOT NULL)
    ),
    CONSTRAINT browser_shift_movement_shift FOREIGN KEY (org_id, shift_id) REFERENCES browser_shift (org_id, id),
    CONSTRAINT browser_shift_movement_actor FOREIGN KEY (org_id, actor_id) REFERENCES "user" (org_id, id)
);
CREATE INDEX browser_shift_movement_of ON browser_shift_movement (org_id, shift_id);

CREATE TRIGGER browser_shift_event_append_only BEFORE DELETE OR UPDATE ON browser_shift_event
    FOR EACH ROW EXECUTE FUNCTION shopper_reject_history_change();
CREATE TRIGGER browser_shift_movement_append_only BEFORE DELETE OR UPDATE ON browser_shift_movement
    FOR EACH ROW EXECUTE FUNCTION shopper_reject_history_change();

-- A Z report never changes once it is made, whichever till made it.
CREATE TRIGGER shift_append_only BEFORE DELETE OR UPDATE ON shift
    FOR EACH ROW EXECUTE FUNCTION shopper_reject_history_change();
CREATE TRIGGER shift_no_truncate BEFORE TRUNCATE ON shift
    FOR EACH STATEMENT EXECUTE FUNCTION shopper_reject_history_change();
CREATE TRIGGER shift_tender_append_only BEFORE DELETE OR UPDATE ON shift_tender
    FOR EACH ROW EXECUTE FUNCTION shopper_reject_history_change();
CREATE TRIGGER shift_tender_no_truncate BEFORE TRUNCATE ON shift_tender
    FOR EACH STATEMENT EXECUTE FUNCTION shopper_reject_history_change();
CREATE TRIGGER shift_movement_append_only BEFORE DELETE OR UPDATE ON shift_movement
    FOR EACH ROW EXECUTE FUNCTION shopper_reject_history_change();
CREATE TRIGGER shift_movement_no_truncate BEFORE TRUNCATE ON shift_movement
    FOR EACH STATEMENT EXECUTE FUNCTION shopper_reject_history_change();
