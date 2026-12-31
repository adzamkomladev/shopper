-- V1 inserts omit seq on rollback. Give both writers the same ordering while the shop lock is held.
CREATE OR REPLACE FUNCTION assign_fiscal_position() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(NEW.org_id::text, 0));
    SELECT coalesce(max(seq), 0) + 1 INTO NEW.seq FROM fiscal_doc
    WHERE org_id = NEW.org_id AND store_id = NEW.store_id;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE TRIGGER fiscal_position BEFORE INSERT ON fiscal_doc
FOR EACH ROW WHEN (NEW.seq IS NULL) EXECUTE FUNCTION assign_fiscal_position();
