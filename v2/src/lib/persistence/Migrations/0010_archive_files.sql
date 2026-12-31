-- The bytes of archives, under the keys v1 used in its blob store. The database refuses bytes that are not the hashed ones.
CREATE TABLE IF NOT EXISTS archive_file (
    id uuid PRIMARY KEY DEFAULT uuidv7(),
    org_id uuid NOT NULL REFERENCES org (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    key text NOT NULL,
    content bytea NOT NULL,
    sha256 text NOT NULL,
    bytes integer NOT NULL,
    CONSTRAINT archive_file_key UNIQUE (org_id, key),
    CONSTRAINT archive_file_sha256 CHECK (sha256 = encode(sha256(content), 'hex')),
    CONSTRAINT archive_file_bytes CHECK (bytes = octet_length(content))
);

-- Fiscal bundles are the tax record: once written they stay as they are.
CREATE OR REPLACE TRIGGER archive_file_fiscal_append_only BEFORE DELETE OR UPDATE ON archive_file
    FOR EACH ROW WHEN (OLD.key LIKE 'fiscal/%') EXECUTE FUNCTION shopper_reject_history_change();
