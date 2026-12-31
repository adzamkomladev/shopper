-- v1's PostgreSQL schema after its migration 0061: the starting point of v2's one forward history.
SET LOCAL statement_timeout = 0;
SET LOCAL lock_timeout = 0;
SET LOCAL idle_in_transaction_session_timeout = 0;
SET LOCAL transaction_timeout = 0;
SET LOCAL client_encoding = 'UTF8';
SET LOCAL standard_conforming_strings = on;
SELECT pg_catalog.set_config('search_path', '', true);
SET LOCAL check_function_bodies = false;
SET LOCAL xmloption = content;
SET LOCAL client_min_messages = warning;
SET LOCAL row_security = off;
CREATE FUNCTION public.assign_branch_code() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE counter integer;
BEGIN
 IF current_setting('shopper.import', true) = 'on' THEN RETURN NEW; END IF;
 UPDATE org SET branch_counter = branch_counter + 1 WHERE id = NEW.org_id RETURNING branch_counter INTO counter;
 NEW.code := 'BR' || lpad(counter::text, greatest(2,length(counter::text)), '0'); RETURN NEW;
END $$;
CREATE FUNCTION public.assign_device_code() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE counter integer;
BEGIN
 IF current_setting('shopper.import', true) = 'on' THEN RETURN NEW; END IF;
 UPDATE branch SET device_counter = device_counter + 1 WHERE org_id = NEW.org_id AND id = NEW.branch_id RETURNING device_counter INTO counter;
 NEW.code := 'T' || lpad(counter::text, greatest(2,length(counter::text)), '0'); RETURN NEW;
END $$;
CREATE FUNCTION public.shopper_check_entry_balance() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  PERFORM shopper_check_journal_entry(NEW.org_id, NEW.id);
  RETURN NULL;
END;
$$;
CREATE FUNCTION public.shopper_check_journal_entry(target_org uuid, entry uuid) RETURNS void
    LANGUAGE plpgsql
    AS $$
DECLARE
  total numeric;
  lines integer;
BEGIN
  SELECT COALESCE(SUM(amount), 0), COUNT(*) INTO total, lines
  FROM journal_line WHERE org_id = target_org AND entry_id = entry;
  IF total <> 0 OR lines < 2 THEN
    RAISE EXCEPTION 'Journal entry % does not balance (% over % lines)', entry, total, lines
      USING ERRCODE = 'check_violation';
  END IF;
END;
$$;
CREATE FUNCTION public.shopper_check_line_balance() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  PERFORM shopper_check_journal_entry(NEW.org_id, NEW.entry_id);
  RETURN NULL;
END;
$$;
CREATE FUNCTION public.shopper_preserve_sale() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  IF TG_OP = 'DELETE' THEN
    IF OLD.org_id::text = current_setting('shopper.replace', true) THEN RETURN OLD; END IF;
    RAISE EXCEPTION 'Accepted sales are immutable';
  END IF;
  IF OLD.store_sequence IS NULL AND NEW.store_sequence > 0 AND
     (to_jsonb(NEW) - 'store_sequence' - 'updated_at') IS NOT DISTINCT FROM
     (to_jsonb(OLD) - 'store_sequence' - 'updated_at') THEN
    NULL;
  ELSIF OLD.receipt_asset_id IS NULL AND NEW.receipt_asset_id IS NOT NULL AND
     (to_jsonb(NEW) - 'receipt_asset_id' - 'updated_at') IS NOT DISTINCT FROM
     (to_jsonb(OLD) - 'receipt_asset_id' - 'updated_at') THEN
    NULL;
  ELSE
    RAISE EXCEPTION 'Only first sale sequence or receipt assignment is allowed';
  END IF;
  NEW.updated_at = clock_timestamp();
  RETURN NEW;
END;
$$;
CREATE FUNCTION public.shopper_reject_history_change() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  IF TG_OP = 'DELETE' AND to_jsonb(OLD)->>'org_id' = current_setting('shopper.replace', true) THEN RETURN OLD; END IF;
  RAISE EXCEPTION 'Shopper history is append-only';
END;
$$;
CREATE FUNCTION public.shopper_relay_lock() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
DECLARE
  row_org uuid := CASE WHEN TG_OP = 'DELETE' THEN OLD.org_id ELSE NEW.org_id END;
BEGIN
  IF row_org::text IS DISTINCT FROM current_setting('shopper.relay', true)
     AND EXISTS (SELECT 1 FROM org WHERE id = row_org AND mode = 'relay') THEN
    RAISE EXCEPTION 'A relay org''s catalogue is written only by its box' USING ERRCODE = 'insufficient_privilege';
  END IF;
  RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
END;
$$;
CREATE FUNCTION public.shopper_require_audit_hash() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  IF NEW.hash IS NULL OR NEW.prev_hash IS NULL OR NEW.chain_seq IS NULL THEN
    RAISE EXCEPTION 'New audit entries require a hash chain';
  END IF;
  RETURN NEW;
END;
$$;
CREATE FUNCTION public.shopper_seed_ledger(target uuid) RETURNS void
    LANGUAGE sql
    AS $$
  INSERT INTO ledger_account (org_id, code, name, type, system_key)
  SELECT target, a.code, a.name, a.type, a.system_key
  FROM (VALUES
    ('1000', 'Cash in drawers', 'asset', 'cash_drawer'),
    ('1010', 'Cash in safe', 'asset', 'cash_safe'),
    ('1020', 'Bank', 'asset', 'bank'),
    ('1030', 'MoMo clearing', 'asset', 'momo_clearing'),
    ('1040', 'Card clearing', 'asset', 'card_clearing'),
    ('1100', 'Customer accounts', 'asset', 'receivables'),
    ('1200', 'Inventory', 'asset', 'inventory'),
    ('2000', 'Goods received, not billed', 'liability', 'goods_received'),
    ('2100', 'VAT payable', 'liability', 'vat'),
    ('2110', 'NHIL payable', 'liability', 'nhil'),
    ('2120', 'GETFund levy payable', 'liability', 'getfund'),
    ('2130', 'COVID-19 levy payable', 'liability', 'covid'),
    ('2300', 'Loyalty points', 'liability', 'loyalty'),
    ('3000', 'Owner''s equity', 'equity', 'owner_equity'),
    ('3100', 'Retained earnings', 'equity', 'retained_earnings'),
    ('4000', 'Sales', 'income', 'sales'),
    ('4010', 'Sales returns', 'income', 'sales_returns'),
    ('4100', 'Account interest', 'income', 'interest'),
    ('4200', 'Cash rounding', 'income', 'rounding'),
    ('4300', 'Cash over/short', 'income', 'over_short'),
    ('5000', 'Cost of goods sold', 'expense', 'cogs'),
    ('5100', 'Stock shrinkage', 'expense', 'shrinkage'),
    ('5200', 'Payment fees', 'expense', 'fees'),
    ('5300', 'Loyalty rewards', 'expense', 'rewards')
  ) AS a(code, name, type, system_key)
  ON CONFLICT DO NOTHING;
$$;
CREATE FUNCTION public.shopper_seed_org_ledger() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  IF current_setting('shopper.import', true) = 'on' THEN RETURN NEW; END IF;
  PERFORM shopper_seed_ledger(NEW.id);
  RETURN NEW;
END;
$$;
CREATE FUNCTION public.shopper_touch_updated_at() RETURNS trigger
    LANGUAGE plpgsql
    AS $$
BEGIN
  NEW.updated_at = clock_timestamp();
  RETURN NEW;
END;
$$;
SET LOCAL default_tablespace = '';
SET LOCAL default_table_access_method = heap;
CREATE TABLE public.account (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    account_id text NOT NULL,
    provider_id text NOT NULL,
    user_id uuid NOT NULL,
    access_token text,
    refresh_token text,
    id_token text,
    access_token_expires_at timestamp with time zone,
    refresh_token_expires_at timestamp with time zone,
    scope text,
    password text
);
CREATE TABLE public.account_hold (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid NOT NULL,
    kind text NOT NULL,
    amount bigint,
    points integer,
    point_value bigint,
    branch_id uuid NOT NULL,
    device_id uuid NOT NULL,
    cashier_id uuid NOT NULL,
    status text DEFAULT 'held'::text NOT NULL,
    sale_id uuid,
    CONSTRAINT account_hold_kind CHECK ((kind = ANY (ARRAY['credit'::text, 'loyalty'::text]))),
    CONSTRAINT account_hold_size CHECK ((((kind = 'credit'::text) AND (amount > 0) AND (points IS NULL) AND (point_value IS NULL)) OR ((kind = 'loyalty'::text) AND (points > 0) AND (point_value > 0) AND (amount IS NULL)))),
    CONSTRAINT account_hold_status CHECK ((status = ANY (ARRAY['held'::text, 'consumed'::text, 'released'::text])))
);
CREATE TABLE public.approval_request (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    device_id uuid NOT NULL,
    requested_by uuid NOT NULL,
    kind text NOT NULL,
    subject jsonb NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    decided_by uuid,
    decided_at timestamp with time zone,
    decline_reason text,
    expires_at timestamp with time zone NOT NULL,
    consumed_at timestamp with time zone,
    consumed_by uuid,
    CONSTRAINT approval_request_decision CHECK (((status = ANY (ARRAY['approved'::text, 'declined'::text])) = ((decided_by IS NOT NULL) AND (decided_at IS NOT NULL)))),
    CONSTRAINT approval_request_kind CHECK ((kind = ANY (ARRAY['refund'::text, 'discount'::text]))),
    CONSTRAINT approval_request_status CHECK ((status = ANY (ARRAY['pending'::text, 'approved'::text, 'declined'::text, 'expired'::text])))
);
CREATE TABLE public.archive_import (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'uploading'::text NOT NULL,
    licence_id uuid NOT NULL,
    manifest jsonb NOT NULL,
    signature text NOT NULL,
    received jsonb DEFAULT '[]'::jsonb NOT NULL,
    credentials jsonb,
    relocations jsonb DEFAULT '{}'::jsonb NOT NULL,
    error text,
    completed_at timestamp with time zone,
    report jsonb
);
CREATE TABLE public.archive_key (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    private_key text NOT NULL,
    public_key text NOT NULL
);
CREATE TABLE public.asset (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    purpose text NOT NULL,
    visibility text NOT NULL,
    bucket text NOT NULL,
    key text NOT NULL,
    file_name text NOT NULL,
    content_type text NOT NULL,
    size_bytes integer NOT NULL,
    sha256 text NOT NULL,
    expires_at timestamp with time zone,
    actor_id uuid,
    verified_sha256 text,
    CONSTRAINT asset_policy CHECK ((((purpose = 'catalogue_import'::text) AND (bucket = 'imports'::text) AND (expires_at IS NOT NULL)) OR ((purpose = 'sync_snapshot'::text) AND (bucket = 'snapshots'::text) AND (expires_at IS NULL)) OR ((purpose = 'sale_receipt'::text) AND (bucket = 'receipts'::text) AND (expires_at IS NULL)) OR ((purpose = 'kyb_document'::text) AND (bucket = 'receipts'::text) AND (expires_at IS NULL)) OR ((purpose = 'product_image'::text) AND (bucket = 'receipts'::text) AND (expires_at IS NULL)))),
    CONSTRAINT asset_private CHECK ((visibility = 'private'::text)),
    CONSTRAINT asset_sha256 CHECK ((sha256 ~ '^[a-f0-9]{64}$'::text)),
    CONSTRAINT asset_size CHECK ((size_bytes >= 0))
);
CREATE TABLE public.audit_anchor (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    day date NOT NULL,
    stream text NOT NULL,
    chain_seq bigint NOT NULL,
    hash text NOT NULL,
    CONSTRAINT audit_anchor_hash CHECK (((hash ~ '^[0-9a-f]{64}$'::text) AND (chain_seq >= 0)))
);
CREATE TABLE public.audit_log (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    command text NOT NULL,
    actor_id uuid,
    app_version text NOT NULL,
    payload jsonb NOT NULL,
    role text,
    device_id uuid,
    branch_id uuid,
    entity text,
    entity_id uuid,
    before jsonb,
    after jsonb,
    reason text,
    approver_id uuid,
    device_time timestamp with time zone,
    chain_seq bigint,
    prev_hash text,
    hash text,
    CONSTRAINT audit_chain_shape CHECK ((((hash IS NULL) AND (prev_hash IS NULL) AND (chain_seq IS NULL)) OR ((hash IS NOT NULL) AND (prev_hash IS NOT NULL) AND (chain_seq IS NOT NULL) AND (hash ~ '^[0-9a-f]{64}$'::text) AND (prev_hash ~ '^[0-9a-f]{64}$'::text) AND (chain_seq > 0))))
);
CREATE TABLE public.barcode_mapping (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    prefix integer NOT NULL,
    product_start integer NOT NULL,
    product_length integer NOT NULL,
    value_start integer NOT NULL,
    value_length integer NOT NULL,
    kind text NOT NULL,
    unit text,
    decimals integer NOT NULL,
    CONSTRAINT barcode_mapping_decimals CHECK (((decimals >= 0) AND (decimals <= 4))),
    CONSTRAINT barcode_mapping_kind CHECK ((((kind = 'weight'::text) AND (unit = ANY (ARRAY['g'::text, 'kg'::text]))) OR ((kind = 'price'::text) AND (unit IS NULL)))),
    CONSTRAINT barcode_mapping_prefix CHECK (((prefix >= 20) AND (prefix <= 29))),
    CONSTRAINT barcode_mapping_slices CHECK (((product_start >= 2) AND (product_length >= 1) AND ((product_start + product_length) <= 12) AND (value_start >= 2) AND (value_length >= 1) AND ((value_start + value_length) <= 12) AND (((product_start + product_length) <= value_start) OR ((value_start + value_length) <= product_start))))
);
CREATE TABLE public.box_move (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'open'::text NOT NULL,
    requested_by uuid,
    export_job_id uuid NOT NULL,
    licence_id uuid,
    licence jsonb,
    box_upstream text,
    relocations jsonb DEFAULT '{}'::jsonb NOT NULL,
    report jsonb,
    error text,
    completed_at timestamp with time zone
);
CREATE TABLE public.branch (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    name text NOT NULL,
    code text DEFAULT ''::text NOT NULL,
    device_counter integer DEFAULT 0 NOT NULL,
    alert_phones text[] DEFAULT '{}'::text[] NOT NULL,
    CONSTRAINT branch_alert_phones CHECK ((cardinality(alert_phones) <= 3))
);
CREATE TABLE public.branch_fulfilment (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    pickup boolean DEFAULT true NOT NULL,
    delivery boolean DEFAULT false NOT NULL,
    delivery_fee bigint DEFAULT 0 NOT NULL,
    opens time without time zone DEFAULT '08:00:00'::time without time zone NOT NULL,
    closes time without time zone DEFAULT '20:00:00'::time without time zone NOT NULL,
    slot_minutes integer DEFAULT 60 NOT NULL,
    slot_capacity integer DEFAULT 10 NOT NULL,
    lead_minutes integer DEFAULT 60 NOT NULL,
    CONSTRAINT branch_fulfilment_capacity CHECK (((slot_capacity >= 1) AND (slot_capacity <= 500))),
    CONSTRAINT branch_fulfilment_fee CHECK ((delivery_fee >= 0)),
    CONSTRAINT branch_fulfilment_hours CHECK ((closes > opens)),
    CONSTRAINT branch_fulfilment_lead CHECK (((lead_minutes >= 0) AND (lead_minutes <= 2880))),
    CONSTRAINT branch_fulfilment_slot CHECK ((slot_minutes = ANY (ARRAY[30, 60, 120])))
);
CREATE TABLE public.cashier_pin (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    user_id uuid NOT NULL,
    pin_hash text NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    locked_until timestamp with time zone,
    CONSTRAINT cashier_pin_attempts_check CHECK ((attempts >= 0))
);
CREATE TABLE public.cashier_session (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    device_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    user_id uuid NOT NULL,
    role_id uuid NOT NULL,
    token_hash text DEFAULT ('moved:'::text || uuidv7()) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    issued_at timestamp with time zone DEFAULT now() NOT NULL,
    permissions jsonb DEFAULT '[]'::jsonb NOT NULL,
    role_name text DEFAULT ''::text NOT NULL,
    parent_session_id uuid
);
CREATE TABLE public.category (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    name text NOT NULL,
    parent_id uuid,
    online_visible boolean DEFAULT true NOT NULL
);
CREATE TABLE public.product (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sku text NOT NULL,
    name text NOT NULL,
    category_id uuid,
    supplier_id uuid,
    tax_class_id uuid NOT NULL,
    base_unit text NOT NULL,
    online_visible boolean DEFAULT false NOT NULL,
    archived_at timestamp with time zone,
    final_sale boolean DEFAULT false NOT NULL,
    image_asset_id uuid,
    CONSTRAINT product_base_unit CHECK ((base_unit = ANY (ARRAY['each'::text, 'kg'::text, 'g'::text, 'l'::text, 'ml'::text])))
);
CREATE VIEW public.catalogue_public AS
 SELECT p.org_id,
    p.id AS product_id,
    p.sku,
    p.name,
    p.category_id,
    p.base_unit,
    p.image_asset_id
   FROM ((public.product p
     LEFT JOIN public.category c ON (((c.org_id = p.org_id) AND (c.id = p.category_id))))
     LEFT JOIN public.category d ON (((d.org_id = c.org_id) AND (d.id = c.parent_id))))
  WHERE (p.online_visible AND (p.archived_at IS NULL) AND COALESCE(c.online_visible, true) AND COALESCE(d.online_visible, true));
CREATE TABLE public.cloud_move (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'sealing'::text NOT NULL,
    requested_by uuid,
    cloud_url text NOT NULL,
    export_job_id uuid,
    import_id uuid,
    relocations jsonb DEFAULT '{}'::jsonb NOT NULL,
    error text,
    completed_at timestamp with time zone
);
CREATE TABLE public.credit_entry (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid NOT NULL,
    kind text NOT NULL,
    amount bigint NOT NULL,
    sale_id uuid,
    refund_id uuid,
    hold_id uuid,
    method text,
    shift_id uuid,
    reason text,
    period text,
    actor_id uuid,
    occurred_at timestamp with time zone NOT NULL,
    CONSTRAINT credit_entry_amount CHECK ((amount <> 0)),
    CONSTRAINT credit_entry_kind CHECK ((kind = ANY (ARRAY['charge'::text, 'payment'::text, 'credit_note'::text, 'interest'::text, 'transfer'::text]))),
    CONSTRAINT credit_entry_method CHECK (((kind = 'payment'::text) = (method IS NOT NULL))),
    CONSTRAINT credit_entry_method_value CHECK (((method IS NULL) OR (method = ANY (ARRAY['cash'::text, 'momo'::text, 'card'::text])))),
    CONSTRAINT credit_entry_period CHECK (((kind = 'interest'::text) = (period IS NOT NULL))),
    CONSTRAINT credit_entry_reason CHECK (((kind <> 'credit_note'::text) OR ((reason IS NOT NULL) AND (reason <> ''::text)))),
    CONSTRAINT credit_entry_sign CHECK (((kind = 'transfer'::text) OR ((kind = ANY (ARRAY['charge'::text, 'interest'::text])) AND (amount > 0)) OR ((kind = ANY (ARRAY['payment'::text, 'credit_note'::text])) AND (amount < 0))))
);
CREATE TABLE public.customer (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    name text NOT NULL,
    phone text NOT NULL,
    kind text DEFAULT 'individual'::text NOT NULL,
    business_name text,
    tin text,
    email text,
    credit_limit bigint DEFAULT 0 NOT NULL,
    kyc_verified_at timestamp with time zone,
    version integer DEFAULT 1 NOT NULL,
    archived_at timestamp with time zone,
    merged_into_id uuid,
    created_device_id uuid,
    online_shared_at timestamp with time zone,
    CONSTRAINT customer_business CHECK (((kind <> 'business'::text) OR ((business_name IS NOT NULL) AND (business_name <> ''::text)))),
    CONSTRAINT customer_credit_kyc CHECK (((credit_limit = 0) OR (kyc_verified_at IS NOT NULL))),
    CONSTRAINT customer_credit_limit CHECK ((credit_limit >= 0)),
    CONSTRAINT customer_kind CHECK ((kind = ANY (ARRAY['individual'::text, 'business'::text]))),
    CONSTRAINT customer_merged CHECK (((merged_into_id IS NULL) OR (archived_at IS NOT NULL))),
    CONSTRAINT customer_phone CHECK ((phone ~ '^0[0-9]{9}$'::text)),
    CONSTRAINT customer_tin CHECK (((tin IS NULL) OR (tin ~ '^(?:[A-Z][0-9]{10}|GHA-[0-9]{9}-[0-9])$'::text))),
    CONSTRAINT customer_version_positive CHECK ((version > 0))
);
CREATE TABLE public.device (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    name text NOT NULL,
    code text DEFAULT ''::text NOT NULL,
    receipt_last integer DEFAULT 0 NOT NULL,
    receipt_used integer DEFAULT 0 NOT NULL
);
CREATE TABLE public.device_audit (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    command text NOT NULL,
    role text,
    device_id uuid,
    branch_id uuid,
    entity text,
    entity_id text,
    before jsonb,
    after jsonb,
    reason text,
    approver_id uuid,
    device_time timestamp with time zone,
    chain_seq bigint NOT NULL,
    prev_hash text NOT NULL,
    hash text NOT NULL,
    actor_id uuid,
    app_version text NOT NULL,
    payload jsonb NOT NULL,
    stream_id uuid NOT NULL,
    CONSTRAINT device_audit_chain_shape CHECK (((hash ~ '^[0-9a-f]{64}$'::text) AND (prev_hash ~ '^[0-9a-f]{64}$'::text) AND (chain_seq > 0)))
);
CREATE TABLE public.device_credential (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    device_id uuid NOT NULL,
    token_hash text NOT NULL,
    revoked_at timestamp with time zone
);
CREATE TABLE public.device_enrollment (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    code_hash text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    consumed_at timestamp with time zone
);
CREATE TABLE public.enrollment_attempt (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    locked_until timestamp with time zone NOT NULL,
    CONSTRAINT enrollment_attempt_attempts_check CHECK ((attempts >= 0))
);
CREATE TABLE public.export_job (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'running'::text NOT NULL,
    requested_by uuid,
    files integer DEFAULT 0 NOT NULL,
    rows bigint DEFAULT 0 NOT NULL,
    bytes bigint DEFAULT 0 NOT NULL,
    manifest_sha256 text,
    missing_blobs integer DEFAULT 0 NOT NULL,
    error text,
    completed_at timestamp with time zone
);
CREATE TABLE public.fiscal_archive (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    hour timestamp with time zone NOT NULL,
    key text NOT NULL,
    doc_count integer NOT NULL,
    sha256 text NOT NULL,
    bytes integer NOT NULL
);
CREATE TABLE public.fiscal_doc (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    kind text NOT NULL,
    sale_id uuid,
    refund_id uuid,
    invoice_number text NOT NULL,
    payload jsonb NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    last_error text,
    sdc_id text,
    sdc_counter bigint,
    signature text,
    qr text,
    signed_at timestamp with time zone,
    rejection_code text,
    rejection_message text,
    accepted_at timestamp with time zone,
    archive_id uuid,
    order_id uuid,
    order_refund_id uuid,
    adjustment_credit_id uuid,
    adjustment_invoice_id uuid,
    CONSTRAINT fiscal_doc_accepted CHECK (((status <> 'accepted'::text) OR ((signature IS NOT NULL) AND (accepted_at IS NOT NULL)))),
    CONSTRAINT fiscal_doc_kind CHECK (((kind = 'invoice'::text) = ((refund_id IS NULL) AND (order_refund_id IS NULL) AND (adjustment_credit_id IS NULL)))),
    CONSTRAINT fiscal_doc_kind_value CHECK ((kind = ANY (ARRAY['invoice'::text, 'credit_note'::text]))),
    CONSTRAINT fiscal_doc_source CHECK ((num_nonnulls(sale_id, refund_id, order_id, order_refund_id, adjustment_credit_id, adjustment_invoice_id) = 1)),
    CONSTRAINT fiscal_doc_status CHECK ((status = ANY (ARRAY['pending'::text, 'submitted'::text, 'accepted'::text, 'rejected'::text, 'dead'::text])))
);
CREATE TABLE public.invitation (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    organization_id uuid NOT NULL,
    email text NOT NULL,
    role text DEFAULT 'member'::text NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    inviter_id uuid NOT NULL,
    role_id uuid,
    token_digest text,
    channel text DEFAULT 'email'::text NOT NULL,
    consumed_at timestamp with time zone
);
CREATE TABLE public.invoice (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    reference text NOT NULL,
    period_start date NOT NULL,
    period_end date NOT NULL,
    stores integer NOT NULL,
    terminals integer NOT NULL,
    amount bigint NOT NULL,
    status text DEFAULT 'open'::text NOT NULL,
    checkout_url text,
    reminders integer DEFAULT 0 NOT NULL,
    paid_at timestamp with time zone,
    vat bigint DEFAULT 0 NOT NULL,
    CONSTRAINT invoice_amount CHECK (((amount >= 0) AND ((amount % (100)::bigint) = 0))),
    CONSTRAINT invoice_paid CHECK (((status = 'paid'::text) = (paid_at IS NOT NULL))),
    CONSTRAINT invoice_status CHECK ((status = ANY (ARRAY['open'::text, 'paid'::text, 'void'::text])))
);
CREATE TABLE public.journal_entry (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    posted_on date NOT NULL,
    occurred_at timestamp with time zone NOT NULL,
    source text NOT NULL,
    source_id uuid NOT NULL,
    branch_id uuid,
    memo text NOT NULL,
    reverses_id uuid,
    actor_id uuid,
    CONSTRAINT journal_entry_reversal CHECK (((source = 'reversal'::text) = (reverses_id IS NOT NULL))),
    CONSTRAINT journal_entry_source_kind CHECK ((source = ANY (ARRAY['sale'::text, 'refund'::text, 'order'::text, 'credit'::text, 'loyalty'::text, 'shift'::text, 'stock'::text, 'settlement'::text, 'licence'::text, 'manual'::text, 'reversal'::text])))
);
CREATE TABLE public.journal_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    entry_id uuid NOT NULL,
    account_id uuid NOT NULL,
    amount bigint NOT NULL,
    posted_on date NOT NULL,
    branch_id uuid,
    memo text,
    CONSTRAINT journal_line_amount CHECK ((amount <> 0))
);
CREATE TABLE public.kyb_case (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'draft'::text NOT NULL,
    business_name text,
    registration_number text,
    tin text,
    settlement_bank text,
    settlement_account text,
    directors jsonb DEFAULT '[]'::jsonb NOT NULL,
    documents jsonb DEFAULT '[]'::jsonb NOT NULL,
    checks jsonb DEFAULT '[]'::jsonb NOT NULL,
    version integer DEFAULT 0 NOT NULL,
    submitted_at timestamp with time zone,
    expires_on date,
    reviewer_id text,
    decision_note text,
    decided_at timestamp with time zone,
    renewal_sent_at timestamp with time zone,
    subaccount_code text,
    CONSTRAINT kyb_case_decided CHECK (((status = ANY (ARRAY['approved'::text, 'rejected'::text, 'expired'::text])) = (decided_at IS NOT NULL))),
    CONSTRAINT kyb_case_status CHECK ((status = ANY (ARRAY['draft'::text, 'submitted'::text, 'checks_failed'::text, 'in_review'::text, 'approved'::text, 'rejected'::text, 'expired'::text]))),
    CONSTRAINT kyb_case_version CHECK ((version >= 0))
);
CREATE TABLE public.kyc_case (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid,
    member_id uuid,
    purpose text NOT NULL,
    requested_limit bigint,
    requested_role_id uuid,
    phone text NOT NULL,
    status text DEFAULT 'otp_sent'::text NOT NULL,
    otp_digest text,
    otp_expires_at timestamp with time zone,
    otp_attempts integer DEFAULT 0 NOT NULL,
    otp_sends integer DEFAULT 0 NOT NULL,
    id_type text,
    id_fingerprint text,
    id_masked text,
    full_name text,
    id_sighted boolean DEFAULT false NOT NULL,
    opened_by uuid NOT NULL,
    decided_by uuid,
    decided_at timestamp with time zone,
    decision_note text,
    approved_limit bigint,
    approved_role_id uuid,
    decision_due_at timestamp with time zone,
    CONSTRAINT kyc_case_decision CHECK ((((decided_by IS NULL) = (decided_at IS NULL)) AND ((status <> ALL (ARRAY['approved'::text, 'rejected'::text])) OR (decided_by IS NOT NULL)))),
    CONSTRAINT kyc_case_id CHECK ((((id_type IS NULL) = (id_fingerprint IS NULL)) AND ((id_type IS NULL) = (id_masked IS NULL)))),
    CONSTRAINT kyc_case_id_type CHECK (((id_type IS NULL) OR (id_type = ANY (ARRAY['ghana_card'::text, 'passport'::text, 'voter_id'::text, 'drivers_licence'::text])))),
    CONSTRAINT kyc_case_purpose CHECK ((purpose = ANY (ARRAY['credit'::text, 'role'::text]))),
    CONSTRAINT kyc_case_request CHECK ((((purpose = 'credit'::text) AND (customer_id IS NOT NULL) AND (requested_limit > 0) AND (requested_role_id IS NULL)) OR ((purpose = 'role'::text) AND (member_id IS NOT NULL) AND (requested_role_id IS NOT NULL) AND (requested_limit IS NULL)))),
    CONSTRAINT kyc_case_status CHECK ((status = ANY (ARRAY['otp_sent'::text, 'id_needed'::text, 'review'::text, 'approved'::text, 'rejected'::text, 'expired'::text]))),
    CONSTRAINT kyc_case_subject CHECK (((customer_id IS NULL) <> (member_id IS NULL)))
);
CREATE TABLE public.ledger_account (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    code text NOT NULL,
    name text NOT NULL,
    type text NOT NULL,
    system_key text,
    archived_at timestamp with time zone,
    CONSTRAINT ledger_account_code_format CHECK ((code ~ '^[0-9]{4,6}$'::text)),
    CONSTRAINT ledger_account_system_kept CHECK (((system_key IS NULL) OR (archived_at IS NULL))),
    CONSTRAINT ledger_account_type CHECK ((type = ANY (ARRAY['asset'::text, 'liability'::text, 'equity'::text, 'income'::text, 'expense'::text])))
);
CREATE TABLE public.licence_purchase (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    reference text NOT NULL,
    amount bigint NOT NULL,
    terminals integer NOT NULL,
    maintenance_months integer NOT NULL,
    status text DEFAULT 'open'::text NOT NULL,
    checkout_url text NOT NULL,
    paid_at timestamp with time zone,
    licence_id uuid,
    machine text,
    licence jsonb,
    kind text DEFAULT 'licence'::text NOT NULL,
    renews_licence_id uuid,
    renews_until date,
    vat bigint DEFAULT 0 NOT NULL,
    CONSTRAINT purchase_amount CHECK (((amount >= 0) AND ((amount % (100)::bigint) = 0))),
    CONSTRAINT purchase_kind CHECK ((((kind = 'licence'::text) AND (renews_licence_id IS NULL) AND (renews_until IS NULL)) OR ((kind = 'renewal'::text) AND (renews_licence_id IS NOT NULL) AND (renews_until IS NOT NULL) AND (licence_id IS NULL)))),
    CONSTRAINT purchase_paid CHECK (((status = ANY (ARRAY['open'::text, 'paid'::text])) AND ((status = 'paid'::text) = (paid_at IS NOT NULL))))
);
CREATE TABLE public.licence_revocation (
    licence_id uuid NOT NULL,
    org_id uuid NOT NULL,
    revoked_at timestamp with time zone NOT NULL,
    replaced_by uuid NOT NULL,
    reason text NOT NULL
);
CREATE TABLE public.loyalty_entry (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid NOT NULL,
    reason text NOT NULL,
    points integer NOT NULL,
    sale_id uuid,
    refund_id uuid,
    hold_id uuid,
    rate_bps integer,
    point_value bigint,
    lot_id uuid,
    actor_id uuid,
    occurred_at timestamp with time zone NOT NULL,
    CONSTRAINT loyalty_entry_points CHECK ((points <> 0)),
    CONSTRAINT loyalty_entry_reason CHECK ((reason = ANY (ARRAY['earn'::text, 'redeem'::text, 'reverse'::text, 'expire'::text, 'transfer'::text]))),
    CONSTRAINT loyalty_entry_sign CHECK ((((reason = 'earn'::text) AND (points > 0)) OR ((reason = ANY (ARRAY['redeem'::text, 'expire'::text])) AND (points < 0)) OR (reason = ANY (ARRAY['reverse'::text, 'transfer'::text]))))
);
CREATE TABLE public.loyalty_tier (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    name text NOT NULL,
    min_spend bigint NOT NULL,
    earn_bps integer NOT NULL,
    archived_at timestamp with time zone,
    CONSTRAINT loyalty_tier_values CHECK (((min_spend >= 0) AND ((earn_bps >= 0) AND (earn_bps <= 10000))))
);
CREATE TABLE public.member (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    organization_id uuid NOT NULL,
    user_id uuid NOT NULL,
    role text DEFAULT 'member'::text NOT NULL,
    role_id uuid NOT NULL,
    deactivated_at timestamp with time zone
);
CREATE TABLE public.member_branch (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    member_id uuid NOT NULL,
    branch_id uuid NOT NULL
);
CREATE TABLE public.onboarding (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'setup'::text NOT NULL,
    catalogue_at timestamp with time zone,
    wizard_done_at timestamp with time zone,
    wizard_skipped_at timestamp with time zone,
    first_sale_at timestamp with time zone,
    nudges integer DEFAULT 0 NOT NULL,
    CONSTRAINT onboarding_nudges CHECK (((nudges >= 0) AND (nudges <= 3))),
    CONSTRAINT onboarding_status CHECK ((status = ANY (ARRAY['setup'::text, 'trading'::text]))),
    CONSTRAINT onboarding_trading CHECK (((status = 'trading'::text) = (first_sale_at IS NOT NULL)))
);
CREATE TABLE public.online_availability (
    org_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity_thousandths integer NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE public.online_order (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    channel text DEFAULT 'online'::text NOT NULL,
    status text DEFAULT 'placed'::text NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    inbox_cursor bigint NOT NULL,
    fulfilment text NOT NULL,
    slot_start timestamp with time zone NOT NULL,
    slot_end timestamp with time zone NOT NULL,
    delivery_address jsonb,
    customer_name text NOT NULL,
    customer_phone text NOT NULL,
    shop_account_id uuid,
    view_token_digest text DEFAULT ('moved:'::text || uuidv7()) NOT NULL,
    base bigint NOT NULL,
    vat bigint NOT NULL,
    nhil bigint NOT NULL,
    getfund bigint NOT NULL,
    covid bigint NOT NULL,
    gross bigint NOT NULL,
    hold_expires_at timestamp with time zone NOT NULL,
    placed_at timestamp with time zone DEFAULT now() NOT NULL,
    email text,
    paid_at timestamp with time zone,
    receipt_number text,
    receipt jsonb,
    receipt_asset_id uuid,
    sms_sent_at timestamp with time zone,
    email_sent_at timestamp with time zone,
    accepted_at timestamp with time zone,
    ready_at timestamp with time zone,
    completed_at timestamp with time zone,
    review_asked_at timestamp with time zone,
    fulfilled_gross bigint,
    relay_acked_at timestamp with time zone,
    price_check jsonb,
    customer_id uuid,
    overdue_at timestamp with time zone,
    CONSTRAINT online_order_address CHECK (((fulfilment = 'delivery'::text) = (delivery_address IS NOT NULL))),
    CONSTRAINT online_order_phone_format CHECK ((customer_phone ~ '^0[0-9]{9}$'::text)),
    CONSTRAINT online_order_receipt_issued CHECK (((receipt IS NULL) = (receipt_number IS NULL))),
    CONSTRAINT online_order_slot_order CHECK ((slot_end > slot_start))
);
CREATE TABLE public.online_order_adjustment (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    before_gross bigint NOT NULL,
    after_gross bigint NOT NULL,
    refund_amount bigint NOT NULL,
    refund_id uuid,
    credit_note_number text,
    supplement_number text,
    CONSTRAINT online_order_adjustment_sum CHECK (((after_gross + refund_amount) = before_gross))
);
CREATE TABLE public.online_order_event (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    status text NOT NULL,
    actor_id uuid,
    at timestamp with time zone DEFAULT now() NOT NULL,
    notified_at timestamp with time zone,
    relayed_at timestamp with time zone,
    CONSTRAINT online_order_event_status_value CHECK ((status = ANY (ARRAY['placed'::text, 'expired'::text, 'cancelled'::text, 'paid'::text, 'accepted'::text, 'picking'::text, 'ready'::text, 'out_for_delivery'::text, 'completed'::text, 'refunded'::text])))
);
CREATE TABLE public.online_order_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    "position" integer NOT NULL,
    kind text NOT NULL,
    product_id uuid,
    price_id uuid,
    quantity_thousandths integer NOT NULL,
    gross bigint NOT NULL,
    payload jsonb NOT NULL,
    CONSTRAINT online_order_line_kind CHECK (((kind = 'product'::text) = ((product_id IS NOT NULL) AND (price_id IS NOT NULL)))),
    CONSTRAINT online_order_line_quantity CHECK ((quantity_thousandths > 0))
);
CREATE TABLE public.online_order_pick (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    line_id uuid NOT NULL,
    outcome text NOT NULL,
    picked_thousandths integer NOT NULL,
    substitute_product_id uuid,
    substitute_quantity_thousandths integer,
    substitute_gross bigint,
    substitute_payload jsonb,
    picker_id uuid,
    picked_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT online_order_pick_quantity CHECK ((picked_thousandths >= 0)),
    CONSTRAINT online_order_pick_substitute CHECK (((outcome = 'substituted'::text) = ((substitute_product_id IS NOT NULL) AND (substitute_quantity_thousandths > 0) AND (substitute_gross IS NOT NULL) AND (substitute_payload IS NOT NULL))))
);
CREATE TABLE public.order_payment (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    provider text NOT NULL,
    method text NOT NULL,
    network text,
    phone text NOT NULL,
    amount bigint NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    provider_reference text,
    checkout_url text,
    failure_reason text,
    confirmed_at timestamp with time zone,
    CONSTRAINT order_payment_amount CHECK (((amount > 0) AND ((amount % (100)::bigint) = 0))),
    CONSTRAINT order_payment_confirmed CHECK (((status = 'confirmed'::text) = (confirmed_at IS NOT NULL))),
    CONSTRAINT order_payment_method CHECK ((method = ANY (ARRAY['card'::text, 'momo'::text]))),
    CONSTRAINT order_payment_network CHECK (((method = 'momo'::text) = (network IS NOT NULL))),
    CONSTRAINT order_payment_provider CHECK ((provider = ANY (ARRAY['paystack'::text, 'hubtel'::text]))),
    CONSTRAINT order_payment_status CHECK ((status = ANY (ARRAY['pending'::text, 'otp'::text, 'confirmed'::text, 'failed'::text, 'expired'::text])))
);
CREATE TABLE public.order_refund (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_payment_id uuid NOT NULL,
    amount bigint NOT NULL,
    reason text NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    provider_reference text,
    failure_reason text,
    CONSTRAINT order_refund_amount CHECK (((amount > 0) AND ((amount % (100)::bigint) = 0))),
    CONSTRAINT order_refund_reason CHECK ((reason = ANY (ARRAY['late_payment'::text, 'duplicate_payment'::text, 'not_accepted'::text, 'cancelled'::text, 'declined'::text, 'short_pick'::text, 'not_fulfilled'::text, 'uncollected'::text]))),
    CONSTRAINT order_refund_status CHECK ((status = ANY (ARRAY['pending'::text, 'requested'::text, 'processed'::text, 'failed'::text, 'refund_due'::text])))
);
CREATE TABLE public.order_report_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    source text NOT NULL,
    kind text NOT NULL,
    product_id uuid,
    tender text NOT NULL,
    tax jsonb NOT NULL,
    occurred_at timestamp with time zone NOT NULL,
    CONSTRAINT order_report_line_kind CHECK ((kind = ANY (ARRAY['sale'::text, 'refund'::text]))),
    CONSTRAINT order_report_line_source CHECK ((source = ANY (ARRAY['order'::text, 'adjustment'::text, 'refund'::text]))),
    CONSTRAINT order_report_line_tender CHECK ((tender = ANY (ARRAY['card'::text, 'momo'::text])))
);
CREATE TABLE public.order_review (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    order_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    author_name text NOT NULL,
    rating integer NOT NULL,
    comment text,
    status text DEFAULT 'submitted'::text NOT NULL,
    flag_reason text,
    decided_by uuid,
    decided_at timestamp with time zone,
    published_at timestamp with time zone,
    CONSTRAINT order_review_published CHECK (((status = 'published'::text) = (published_at IS NOT NULL))),
    CONSTRAINT order_review_rating CHECK (((rating >= 1) AND (rating <= 5))),
    CONSTRAINT order_review_status CHECK ((status = ANY (ARRAY['submitted'::text, 'flagged'::text, 'published'::text, 'rejected'::text])))
);
CREATE TABLE public.org (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid GENERATED ALWAYS AS (id) STORED NOT NULL,
    name text NOT NULL,
    mode text DEFAULT 'full'::text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    slug text DEFAULT (uuidv7())::text NOT NULL,
    logo text,
    metadata jsonb,
    branch_counter integer DEFAULT 0 NOT NULL,
    cash_rounding text DEFAULT '10p'::text NOT NULL,
    loyalty_enabled boolean DEFAULT false NOT NULL,
    loyalty_earn_bps integer DEFAULT 0 NOT NULL,
    loyalty_point_value bigint DEFAULT 0 NOT NULL,
    loyalty_expiry_days integer DEFAULT 0 NOT NULL,
    tier_notice_days integer DEFAULT 14 NOT NULL,
    credit_terms_days integer DEFAULT 30 NOT NULL,
    credit_interest_bps integer DEFAULT 0 NOT NULL,
    statement_schedule text DEFAULT 'off'::text NOT NULL,
    statement_day integer DEFAULT 1 NOT NULL,
    statement_channels text[] DEFAULT '{}'::text[] NOT NULL,
    statement_min_balance bigint DEFAULT 0 NOT NULL,
    kyc_id_required boolean DEFAULT false NOT NULL,
    kyc_id_types text[] DEFAULT '{ghana_card,passport,voter_id,drivers_licence}'::text[] NOT NULL,
    tin text,
    vat_registered_from date,
    price_mode text DEFAULT 'inclusive'::text NOT NULL,
    momo_provider text DEFAULT 'paystack'::text NOT NULL,
    update_channel text DEFAULT 'stable'::text NOT NULL,
    ledger_locked_through date,
    online_orders boolean DEFAULT false NOT NULL,
    relay_published_at timestamp with time zone,
    relay_error text,
    online_buffer integer DEFAULT 0 NOT NULL,
    relay_purge_days integer DEFAULT 30 NOT NULL,
    CONSTRAINT org_cash_rounding CHECK ((cash_rounding = ANY (ARRAY['none'::text, '10p'::text]))),
    CONSTRAINT org_credit CHECK (((credit_terms_days >= 0) AND ((credit_interest_bps >= 0) AND (credit_interest_bps <= 10000)))),
    CONSTRAINT org_kyc CHECK (((kyc_id_types <@ ARRAY['ghana_card'::text, 'passport'::text, 'voter_id'::text, 'drivers_licence'::text]) AND ((NOT kyc_id_required) OR (cardinality(kyc_id_types) > 0)))),
    CONSTRAINT org_loyalty CHECK ((((loyalty_earn_bps >= 0) AND (loyalty_earn_bps <= 10000)) AND (loyalty_point_value >= 0) AND (loyalty_expiry_days >= 0) AND (tier_notice_days >= 0) AND ((NOT loyalty_enabled) OR (loyalty_point_value > 0)))),
    CONSTRAINT org_mode CHECK ((mode = ANY (ARRAY['full'::text, 'relay'::text]))),
    CONSTRAINT org_momo_provider CHECK ((momo_provider = ANY (ARRAY['paystack'::text, 'hubtel'::text]))),
    CONSTRAINT org_price_mode CHECK ((price_mode = ANY (ARRAY['inclusive'::text, 'exclusive'::text]))),
    CONSTRAINT org_relay_purge_days CHECK (((relay_purge_days >= 1) AND (relay_purge_days <= 365))),
    CONSTRAINT org_statements CHECK (((statement_schedule = ANY (ARRAY['off'::text, 'monthly'::text])) AND ((statement_day >= 1) AND (statement_day <= 28)) AND (statement_channels <@ ARRAY['sms'::text, 'email'::text]) AND (statement_min_balance >= 0) AND ((statement_schedule = 'off'::text) OR (cardinality(statement_channels) > 0)))),
    CONSTRAINT org_update_channel CHECK ((update_channel = ANY (ARRAY['pilot'::text, 'stable'::text])))
);
CREATE TABLE public.payment (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    device_id uuid NOT NULL,
    cashier_id uuid NOT NULL,
    reference text NOT NULL,
    amount bigint NOT NULL,
    phone text NOT NULL,
    network text NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    provider_reference text,
    failure_reason text,
    phone_fingerprint text,
    provider text DEFAULT 'paystack'::text NOT NULL,
    CONSTRAINT payment_amount CHECK (((amount > 0) AND ((amount % (100)::bigint) = 0))),
    CONSTRAINT payment_network CHECK ((network = ANY (ARRAY['mtn'::text, 'telecel'::text, 'airteltigo'::text]))),
    CONSTRAINT payment_phone_fingerprint CHECK (((phone_fingerprint IS NULL) OR (phone_fingerprint ~ '^[0-9a-f]{64}$'::text))),
    CONSTRAINT payment_provider CHECK ((provider = ANY (ARRAY['paystack'::text, 'hubtel'::text]))),
    CONSTRAINT payment_status CHECK ((status = ANY (ARRAY['pending'::text, 'otp'::text, 'confirmed'::text, 'failed'::text, 'expired'::text])))
);
CREATE TABLE public.payment_event (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    provider text NOT NULL,
    key text NOT NULL,
    reference text NOT NULL,
    kind text NOT NULL,
    CONSTRAINT payment_event_provider CHECK ((provider = ANY (ARRAY['paystack'::text, 'hubtel'::text])))
);
CREATE TABLE public.payment_refund (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    payment_id uuid NOT NULL,
    refund_id uuid NOT NULL,
    amount bigint NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    provider_reference text,
    failure_reason text,
    CONSTRAINT payment_refund_amount CHECK (((amount > 0) AND ((amount % (100)::bigint) = 0))),
    CONSTRAINT payment_refund_status CHECK ((status = ANY (ARRAY['pending'::text, 'processed'::text, 'failed'::text, 'manual'::text])))
);
CREATE TABLE public.permission (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    code text NOT NULL,
    till_allowed boolean DEFAULT false NOT NULL
);
CREATE TABLE public.price (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    product_id uuid NOT NULL,
    branch_id uuid,
    amount bigint NOT NULL,
    valid_from timestamp with time zone NOT NULL,
    valid_to timestamp with time zone,
    reason text,
    CONSTRAINT price_amount_positive CHECK ((amount > 0)),
    CONSTRAINT price_window CHECK (((valid_to IS NULL) OR (valid_to > valid_from)))
);
CREATE TABLE public.product_barcode (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    product_id uuid NOT NULL,
    code text NOT NULL,
    quantity_thousandths integer DEFAULT 1000 NOT NULL,
    CONSTRAINT product_barcode_quantity CHECK ((quantity_thousandths > 0))
);
CREATE TABLE public.product_import (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    file_name text NOT NULL,
    sha256 text NOT NULL,
    rows_total integer NOT NULL,
    rows_ok integer NOT NULL,
    rows_failed integer NOT NULL,
    report jsonb NOT NULL,
    price_valid_from timestamp with time zone NOT NULL,
    actor_id uuid,
    asset_id uuid
);
CREATE TABLE public.receipt_block (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    device_id uuid NOT NULL,
    start integer NOT NULL,
    "end" integer NOT NULL,
    CONSTRAINT receipt_block_check CHECK (((start > 0) AND ("end" >= start)))
);
CREATE TABLE public.receipt_email (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sale_id uuid NOT NULL,
    email text NOT NULL,
    request_key text NOT NULL,
    sent_at timestamp with time zone
);
CREATE TABLE public.refund (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    device_id uuid NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    cashier_id uuid NOT NULL,
    session_id uuid NOT NULL,
    approver_id uuid,
    original_sale_id uuid NOT NULL,
    reason text NOT NULL,
    tender_kind text NOT NULL,
    tender_reference text,
    gross bigint NOT NULL,
    cash_rounding bigint NOT NULL,
    total bigint NOT NULL,
    app_version text NOT NULL,
    event_version bigint DEFAULT 1 NOT NULL,
    device_time timestamp with time zone NOT NULL,
    occurred_at timestamp with time zone NOT NULL,
    accepted_at timestamp with time zone DEFAULT now() NOT NULL,
    receipt jsonb,
    payload jsonb NOT NULL,
    content_hash text NOT NULL,
    account_credit bigint DEFAULT 0 NOT NULL,
    points_returned integer DEFAULT 0 NOT NULL,
    credit_note_number text,
    points_value bigint DEFAULT 0 NOT NULL,
    CONSTRAINT refund_account CHECK (((account_credit >= 0) AND (points_returned >= 0) AND (points_value >= 0))),
    CONSTRAINT refund_amounts CHECK (((gross >= 0) AND (total >= 0))),
    CONSTRAINT refund_event_version_positive CHECK ((event_version > 0)),
    CONSTRAINT refund_tender_kind CHECK ((tender_kind = ANY (ARRAY['cash'::text, 'momo'::text, 'card'::text]))),
    CONSTRAINT refund_tender_reference CHECK (((tender_kind = 'cash'::text) OR ((tender_reference IS NOT NULL) AND (tender_reference <> ''::text))))
);
CREATE TABLE public.refund_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    refund_id uuid NOT NULL,
    original_line_id uuid NOT NULL,
    product_id uuid NOT NULL,
    quantity_thousandths bigint NOT NULL,
    payload jsonb NOT NULL,
    CONSTRAINT refund_line_quantity CHECK ((quantity_thousandths > 0))
);
CREATE TABLE public.registration_audit_log (
    id uuid DEFAULT uuidv7() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    org_id uuid NOT NULL,
    command text NOT NULL,
    role text,
    device_id uuid,
    branch_id uuid,
    entity text,
    entity_id uuid,
    before jsonb,
    after jsonb,
    reason text,
    approver_id uuid,
    device_time timestamp with time zone,
    chain_seq bigint,
    prev_hash text,
    hash text,
    actor_id uuid,
    app_version text NOT NULL,
    payload jsonb NOT NULL,
    CONSTRAINT registration_audit_chain_shape CHECK (((hash IS NOT NULL) AND (prev_hash IS NOT NULL) AND (chain_seq IS NOT NULL) AND (hash ~ '^[0-9a-f]{64}$'::text) AND (prev_hash ~ '^[0-9a-f]{64}$'::text) AND (chain_seq > 0)))
);
CREATE TABLE public.registration_request (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid GENERATED ALWAYS AS (id) STORED NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    email text NOT NULL,
    name text NOT NULL,
    shop_name text NOT NULL,
    shop_code text NOT NULL,
    verification_digest text DEFAULT ('moved:'::text || uuidv7()) NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    verified_at timestamp with time zone,
    completed_at timestamp with time zone,
    result jsonb,
    offer text DEFAULT 'cloud'::text NOT NULL
);
CREATE TABLE public.registration_workflow_run (
    id uuid DEFAULT uuidv7() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    org_id uuid NOT NULL,
    instance_id text NOT NULL,
    type text NOT NULL,
    business_key text NOT NULL,
    status text NOT NULL,
    current_step text NOT NULL,
    CONSTRAINT registration_workflow_business_key CHECK ((instance_id = business_key)),
    CONSTRAINT registration_workflow_status CHECK ((status = ANY (ARRAY['running'::text, 'waiting'::text, 'completed'::text, 'failed'::text, 'compensating'::text, 'compensated'::text])))
);
CREATE TABLE public.registration_workflow_step (
    id uuid DEFAULT uuidv7() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    org_id uuid NOT NULL,
    instance_id text NOT NULL,
    name text NOT NULL,
    output jsonb NOT NULL
);
CREATE TABLE public.relay_box (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    licence_id uuid NOT NULL,
    machine text NOT NULL,
    online_orders boolean DEFAULT false NOT NULL,
    revoked_at timestamp with time zone,
    last_seen_at timestamp with time zone,
    maintenance_until date,
    publish_lag_ms integer,
    last_published_at timestamp with time zone,
    site text
);
CREATE TABLE public.relay_customer (
    org_id uuid NOT NULL,
    id uuid NOT NULL,
    phone text NOT NULL,
    points jsonb NOT NULL,
    published_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE public.relay_nonce (
    org_id uuid NOT NULL,
    licence_id uuid NOT NULL,
    digest text NOT NULL,
    seen_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE public.relay_published (
    org_id uuid NOT NULL,
    entity text NOT NULL,
    entity_id uuid NOT NULL,
    hash text NOT NULL,
    published_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE public.relay_receipt (
    org_id uuid NOT NULL,
    id uuid NOT NULL,
    customer_id uuid NOT NULL,
    receipt_number text,
    occurred_at timestamp with time zone NOT NULL,
    total bigint,
    status text NOT NULL,
    branch_name text NOT NULL,
    receipt jsonb
);
CREATE TABLE public.reorder_point (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    product_id uuid NOT NULL,
    level_thousandths bigint NOT NULL,
    CONSTRAINT reorder_point_level CHECK ((level_thousandths >= 0))
);
CREATE TABLE public.report_product (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    day date NOT NULL,
    product_id uuid NOT NULL,
    quantity bigint NOT NULL,
    gross bigint NOT NULL,
    discount bigint NOT NULL,
    tax bigint NOT NULL,
    net bigint NOT NULL,
    cost bigint NOT NULL,
    uncosted bigint NOT NULL,
    refund_quantity bigint NOT NULL,
    refund_gross bigint NOT NULL,
    refund_net bigint NOT NULL,
    refund_cost bigint NOT NULL
);
CREATE TABLE public.report_sales (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    day date NOT NULL,
    hour smallint NOT NULL,
    cashier_id uuid,
    sales integer NOT NULL,
    items bigint NOT NULL,
    gross bigint NOT NULL,
    discount bigint NOT NULL,
    tax bigint NOT NULL,
    vat bigint NOT NULL,
    nhil bigint NOT NULL,
    getfund bigint NOT NULL,
    covid bigint NOT NULL,
    net bigint NOT NULL,
    rounding bigint NOT NULL,
    refunds integer NOT NULL,
    refund_gross bigint NOT NULL,
    refund_tax bigint NOT NULL,
    refund_vat bigint NOT NULL,
    refund_nhil bigint NOT NULL,
    refund_getfund bigint NOT NULL,
    refund_covid bigint NOT NULL,
    refund_net bigint NOT NULL,
    refund_rounding bigint NOT NULL,
    CONSTRAINT report_sales_hour CHECK (((hour >= 0) AND (hour <= 23)))
);
CREATE TABLE public.report_tender (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    day date NOT NULL,
    kind text NOT NULL,
    count integer NOT NULL,
    amount bigint NOT NULL,
    refunded bigint NOT NULL
);
CREATE TABLE public.role (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    name text NOT NULL,
    protected_owner boolean DEFAULT false NOT NULL,
    archived_at timestamp with time zone
);
CREATE TABLE public.role_permission (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    role_id uuid NOT NULL,
    permission_id uuid NOT NULL
);
CREATE TABLE public.sale (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    device_id uuid NOT NULL,
    local_id uuid NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    cashier_id uuid NOT NULL,
    session_id uuid NOT NULL,
    app_version text NOT NULL,
    event_version bigint DEFAULT 1 NOT NULL,
    device_time timestamp with time zone NOT NULL,
    accepted_at timestamp with time zone DEFAULT now() NOT NULL,
    payload jsonb NOT NULL,
    content_hash text NOT NULL,
    store_sequence bigint,
    receipt_number text,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'completed'::text NOT NULL,
    total bigint,
    cash_rounding bigint DEFAULT 0 NOT NULL,
    paid bigint,
    change bigint DEFAULT 0 NOT NULL,
    receipt jsonb,
    receipt_asset_id uuid,
    customer_id uuid,
    CONSTRAINT sale_event_version_positive CHECK ((event_version > 0)),
    CONSTRAINT sale_sequence_positive CHECK (((store_sequence IS NULL) OR (store_sequence > 0)))
);
CREATE TABLE public.sale_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sale_id uuid NOT NULL,
    product_id uuid NOT NULL,
    price_id uuid NOT NULL,
    tax_rule_id uuid NOT NULL,
    payload jsonb NOT NULL
);
CREATE TABLE public.sale_tender (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sale_id uuid NOT NULL,
    "position" integer NOT NULL,
    kind text NOT NULL,
    amount bigint NOT NULL,
    reference text,
    approval_code text,
    last4 text,
    network text,
    payment_id uuid,
    hold_id uuid,
    CONSTRAINT sale_tender_amount CHECK (((amount > 0) OR ((kind = 'cash'::text) AND (amount = 0)))),
    CONSTRAINT sale_tender_hold CHECK (((kind = ANY (ARRAY['credit'::text, 'loyalty'::text])) = (hold_id IS NOT NULL))),
    CONSTRAINT sale_tender_kind CHECK ((kind = ANY (ARRAY['cash'::text, 'momo'::text, 'card'::text, 'credit'::text, 'loyalty'::text]))),
    CONSTRAINT sale_tender_momo_payment CHECK (((kind <> 'momo'::text) OR (payment_id IS NOT NULL))),
    CONSTRAINT sale_tender_position CHECK (("position" >= 0))
);
CREATE TABLE public.session (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    user_id uuid NOT NULL,
    token text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    ip_address text,
    user_agent text,
    active_organization_id uuid
);
CREATE TABLE public.session_key (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    key text NOT NULL
);
CREATE TABLE public.settlement (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    provider text NOT NULL,
    provider_id text NOT NULL,
    settled_on date NOT NULL,
    amount bigint NOT NULL,
    fees bigint NOT NULL,
    CONSTRAINT settlement_provider CHECK ((provider = ANY (ARRAY['paystack'::text, 'hubtel'::text])))
);
CREATE TABLE public.settlement_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    settlement_id uuid NOT NULL,
    payment_id uuid NOT NULL,
    amount bigint NOT NULL,
    fee bigint NOT NULL,
    flag text NOT NULL,
    CONSTRAINT settlement_line_flag CHECK ((flag = ANY (ARRAY['ok'::text, 'amount_mismatch'::text])))
);
CREATE TABLE public.shift (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    device_id uuid NOT NULL,
    store_id uuid NOT NULL,
    branch_id uuid NOT NULL,
    opened_at timestamp with time zone NOT NULL,
    opened_by uuid NOT NULL,
    closed_at timestamp with time zone NOT NULL,
    closed_by uuid NOT NULL,
    session_id uuid NOT NULL,
    approver_id uuid,
    "float" bigint NOT NULL,
    variance_threshold bigint NOT NULL,
    expected_cash bigint NOT NULL,
    declared_cash bigint NOT NULL,
    report jsonb NOT NULL,
    anchor_seq bigint NOT NULL,
    anchor_hash text NOT NULL,
    event_version bigint DEFAULT 1 NOT NULL,
    accepted_at timestamp with time zone DEFAULT now() NOT NULL,
    content_hash text NOT NULL,
    CONSTRAINT shift_amounts CHECK ((("float" >= 0) AND (variance_threshold >= 0) AND (declared_cash >= 0))),
    CONSTRAINT shift_anchor CHECK (((anchor_seq >= 0) AND (anchor_hash ~ '^[0-9a-f]{64}$'::text))),
    CONSTRAINT shift_event_version_positive CHECK ((event_version > 0))
);
CREATE TABLE public.shift_movement (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    shift_id uuid NOT NULL,
    kind text NOT NULL,
    amount bigint NOT NULL,
    reason text,
    actor_id uuid NOT NULL,
    at timestamp with time zone NOT NULL,
    CONSTRAINT shift_movement_kind CHECK ((((kind = 'drop'::text) AND (amount > 0)) OR ((kind = 'no_sale'::text) AND (amount = 0) AND (reason IS NOT NULL))))
);
CREATE TABLE public.shift_tender (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    shift_id uuid NOT NULL,
    tender text NOT NULL,
    sales bigint NOT NULL,
    refunds bigint NOT NULL,
    expected bigint NOT NULL,
    declared bigint NOT NULL,
    variance bigint NOT NULL,
    CONSTRAINT shift_tender_kind CHECK ((tender = ANY (ARRAY['cash'::text, 'momo'::text, 'card'::text]))),
    CONSTRAINT shift_tender_variance CHECK ((variance = (declared - expected)))
);
CREATE TABLE public.shop_account (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    phone text NOT NULL,
    name text,
    email text,
    CONSTRAINT shop_account_phone_format CHECK ((phone ~ '^0[0-9]{9}$'::text))
);
CREATE TABLE public.shop_address (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    account_id uuid NOT NULL,
    label text NOT NULL,
    line1 text NOT NULL,
    area text NOT NULL,
    city text NOT NULL,
    landmark text,
    phone text NOT NULL,
    is_default boolean DEFAULT false NOT NULL,
    CONSTRAINT shop_address_phone_format CHECK ((phone ~ '^0[0-9]{9}$'::text))
);
CREATE TABLE public.shop_login (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    phone text NOT NULL,
    otp_digest text,
    expires_at timestamp with time zone NOT NULL,
    sends integer DEFAULT 1 NOT NULL,
    attempts integer DEFAULT 0 NOT NULL,
    verified_at timestamp with time zone,
    CONSTRAINT shop_login_attempts CHECK (((attempts >= 0) AND (attempts <= 5))),
    CONSTRAINT shop_login_phone_format CHECK ((phone ~ '^0[0-9]{9}$'::text)),
    CONSTRAINT shop_login_sends CHECK (((sends >= 1) AND (sends <= 3)))
);
CREATE TABLE public.shop_session (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    account_id uuid NOT NULL,
    token_digest text NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone
);
CREATE TABLE public.shopper_meta (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    product_version text NOT NULL,
    schema_version integer NOT NULL,
    sync_protocol integer NOT NULL,
    archive_format integer NOT NULL,
    event text NOT NULL,
    CONSTRAINT meta_event CHECK ((event = ANY (ARRAY['install'::text, 'upgrade'::text]))),
    CONSTRAINT meta_versions CHECK (((schema_version > 0) AND (sync_protocol > 0) AND (archive_format > 0)))
);
CREATE TABLE public.statement_delivery (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid NOT NULL,
    link_id uuid,
    channel text NOT NULL,
    period_from date NOT NULL,
    period_to date NOT NULL,
    status text DEFAULT 'queued'::text NOT NULL,
    provider_reference text,
    actor_id uuid,
    CONSTRAINT statement_delivery_channel CHECK ((channel = ANY (ARRAY['sms'::text, 'email'::text, 'pdf'::text]))),
    CONSTRAINT statement_delivery_period_order CHECK ((period_from <= period_to)),
    CONSTRAINT statement_delivery_status CHECK ((status = ANY (ARRAY['queued'::text, 'sent'::text, 'failed'::text])))
);
CREATE TABLE public.statement_link (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid NOT NULL,
    period_from date NOT NULL,
    period_to date NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    viewed_at timestamp with time zone,
    view_count integer DEFAULT 0 NOT NULL,
    created_by uuid NOT NULL,
    CONSTRAINT statement_link_period CHECK ((period_from <= period_to)),
    CONSTRAINT statement_link_views CHECK ((view_count >= 0))
);
CREATE TABLE public.stock_alert (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    product_id uuid NOT NULL,
    level_thousandths bigint NOT NULL,
    on_hand_thousandths bigint NOT NULL,
    raised_at timestamp with time zone DEFAULT now() NOT NULL,
    cleared_at timestamp with time zone,
    sent_at timestamp with time zone,
    kind text DEFAULT 'low'::text NOT NULL,
    CONSTRAINT stock_alert_kind CHECK ((kind = ANY (ARRAY['low'::text, 'negative'::text])))
);
CREATE TABLE public.stock_document (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    device_id uuid,
    actor_id uuid NOT NULL,
    kind text NOT NULL,
    occurred_at timestamp with time zone NOT NULL,
    content_hash text NOT NULL,
    payload jsonb NOT NULL,
    accepted_at timestamp with time zone DEFAULT now() NOT NULL,
    supplier_id uuid,
    cause text,
    CONSTRAINT stock_document_cause CHECK (((kind = 'adjustment'::text) = (cause IS NOT NULL))),
    CONSTRAINT stock_document_cause_value CHECK (((cause IS NULL) OR (cause = ANY (ARRAY['damaged'::text, 'expired'::text, 'theft'::text, 'found'::text, 'other'::text])))),
    CONSTRAINT stock_document_kind CHECK ((kind = ANY (ARRAY['count'::text, 'receipt'::text, 'adjustment'::text]))),
    CONSTRAINT stock_document_receipt_source CHECK (((kind <> 'receipt'::text) OR (device_id IS NOT NULL) OR (supplier_id IS NOT NULL)))
);
CREATE TABLE public.stock_hold (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    product_id uuid NOT NULL,
    order_id uuid NOT NULL,
    quantity_thousandths integer NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    released_at timestamp with time zone,
    release_reason text,
    CONSTRAINT stock_hold_quantity CHECK ((quantity_thousandths > 0)),
    CONSTRAINT stock_hold_release CHECK (((released_at IS NULL) = (release_reason IS NULL)))
);
CREATE TABLE public.stock_movement (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    product_id uuid NOT NULL,
    sale_id uuid,
    sale_line_id uuid,
    quantity_thousandths bigint NOT NULL,
    reason text NOT NULL,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL,
    document_id uuid,
    refund_id uuid,
    refund_line_id uuid,
    unit_cost bigint,
    order_id uuid,
    CONSTRAINT stock_movement_document CHECK (((reason <> ALL (ARRAY['count'::text, 'receipt'::text])) OR (document_id IS NOT NULL))),
    CONSTRAINT stock_movement_quantity CHECK ((quantity_thousandths <> 0)),
    CONSTRAINT stock_movement_reason CHECK ((reason = ANY (ARRAY['sale'::text, 'adjustment'::text, 'return'::text, 'count'::text, 'receipt'::text]))),
    CONSTRAINT stock_movement_receipt CHECK (((reason <> 'receipt'::text) OR (quantity_thousandths > 0))),
    CONSTRAINT stock_movement_return CHECK (((reason <> 'return'::text) OR (((refund_id IS NOT NULL) OR (order_id IS NOT NULL)) AND (quantity_thousandths > 0)))),
    CONSTRAINT stock_movement_sale CHECK (((reason <> 'sale'::text) OR (((sale_id IS NOT NULL) OR (order_id IS NOT NULL)) AND (quantity_thousandths < 0)))),
    CONSTRAINT stock_movement_unit_cost CHECK (((unit_cost IS NULL) OR ((reason = 'receipt'::text) AND (unit_cost >= 0))))
);
CREATE TABLE public.stock_take (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    branch_id uuid NOT NULL,
    scope text NOT NULL,
    category_id uuid,
    status text DEFAULT 'open'::text NOT NULL,
    started_by uuid NOT NULL,
    closed_by uuid,
    closed_at timestamp with time zone,
    CONSTRAINT stock_take_category CHECK (((scope = 'category'::text) = (category_id IS NOT NULL))),
    CONSTRAINT stock_take_scope CHECK ((scope = ANY (ARRAY['full'::text, 'category'::text]))),
    CONSTRAINT stock_take_status CHECK ((status = ANY (ARRAY['open'::text, 'posted'::text, 'cancelled'::text])))
);
CREATE TABLE public.stock_take_line (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    take_id uuid NOT NULL,
    product_id uuid NOT NULL,
    counted_thousandths bigint,
    counted_at timestamp with time zone,
    counted_by uuid,
    expected_thousandths bigint,
    CONSTRAINT stock_take_line_count_set CHECK ((((counted_thousandths IS NULL) = (counted_at IS NULL)) AND ((counted_at IS NULL) = (counted_by IS NULL)))),
    CONSTRAINT stock_take_line_counted CHECK ((counted_thousandths >= 0))
);
CREATE TABLE public.store (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    name text NOT NULL,
    cash_rounding_step bigint DEFAULT 100 NOT NULL,
    last_seq bigint DEFAULT 0 NOT NULL,
    opens_at time without time zone DEFAULT '07:00:00'::time without time zone NOT NULL,
    closes_at time without time zone DEFAULT '21:00:00'::time without time zone NOT NULL,
    CONSTRAINT positive_cash_rounding_step CHECK ((cash_rounding_step > 0)),
    CONSTRAINT store_hours CHECK ((closes_at > opens_at)),
    CONSTRAINT store_sequence_nonnegative CHECK ((last_seq >= 0))
);
CREATE TABLE public.store_change (
    org_id uuid NOT NULL,
    store_id uuid NOT NULL,
    seq bigint NOT NULL,
    id uuid DEFAULT uuidv7() NOT NULL,
    entity text NOT NULL,
    entity_id uuid NOT NULL,
    op text NOT NULL,
    v integer NOT NULL,
    payload jsonb NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    CONSTRAINT store_change_entity CHECK ((entity = ANY (ARRAY['product'::text, 'price'::text, 'tax-rule'::text, 'barcode-mapping'::text, 'customer'::text, 'org-setting'::text, 'fiscal-doc'::text]))),
    CONSTRAINT store_change_op CHECK ((op = ANY (ARRAY['upsert'::text, 'delete'::text])))
);
CREATE TABLE public.store_day (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    store_id uuid NOT NULL,
    day date NOT NULL,
    status text DEFAULT 'pending'::text NOT NULL,
    opened_at timestamp with time zone,
    closed_at timestamp with time zone,
    rolled_at timestamp with time zone,
    summary jsonb,
    CONSTRAINT store_day_status CHECK ((status = ANY (ARRAY['pending'::text, 'open'::text, 'closed'::text])))
);
CREATE TABLE public.subscription (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'active'::text NOT NULL,
    billing_day integer NOT NULL,
    next_invoice_on date NOT NULL,
    CONSTRAINT subscription_billing_day CHECK (((billing_day >= 1) AND (billing_day <= 28))),
    CONSTRAINT subscription_status CHECK ((status = ANY (ARRAY['active'::text, 'past_due'::text, 'read_only'::text])))
);
CREATE TABLE public.supplier (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    name text NOT NULL,
    phone text,
    email text,
    tin text
);
CREATE TABLE public.tax_class (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    code text NOT NULL,
    name text NOT NULL,
    CONSTRAINT tax_class_code CHECK ((code = ANY (ARRAY['standard'::text, 'zero-rated'::text, 'exempt'::text])))
);
CREATE TABLE public.tax_rule (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    effective_from date NOT NULL,
    vat_bps integer NOT NULL,
    nhil_bps integer NOT NULL,
    getfund_bps integer NOT NULL,
    covid_bps integer NOT NULL,
    source text NOT NULL,
    CONSTRAINT tax_rates CHECK ((((vat_bps >= 0) AND (vat_bps <= 10000)) AND ((nhil_bps >= 0) AND (nhil_bps <= 10000)) AND ((getfund_bps >= 0) AND (getfund_bps <= 10000)) AND ((covid_bps >= 0) AND (covid_bps <= 10000))))
);
CREATE TABLE public.tier_notice (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_id uuid NOT NULL,
    from_tier_id uuid NOT NULL,
    to_tier_id uuid,
    effective_on date NOT NULL,
    sent_at timestamp with time zone,
    channel text,
    CONSTRAINT tier_notice_channel CHECK (((channel IS NULL) OR (channel = ANY (ARRAY['sms'::text, 'email'::text])))),
    CONSTRAINT tier_notice_sent CHECK (((sent_at IS NULL) = (channel IS NULL)))
);
CREATE TABLE public."user" (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    email text NOT NULL,
    name text NOT NULL,
    email_verified boolean DEFAULT false NOT NULL,
    image text,
    password_attempts integer DEFAULT 0 NOT NULL,
    password_locked_until timestamp with time zone
);
CREATE TABLE public.vat_return (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    period text NOT NULL,
    input_vat bigint DEFAULT 0 NOT NULL,
    input_nhil bigint DEFAULT 0 NOT NULL,
    input_getfund bigint DEFAULT 0 NOT NULL,
    CONSTRAINT vat_return_input CHECK (((input_vat >= 0) AND (input_nhil >= 0) AND (input_getfund >= 0))),
    CONSTRAINT vat_return_period CHECK ((period ~ '^\d{4}-(0[1-9]|1[0-2])$'::text))
);
CREATE TABLE public.verification (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    identifier text NOT NULL,
    value text NOT NULL,
    expires_at timestamp with time zone NOT NULL
);
CREATE TABLE public.workflow_run (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    instance_id text NOT NULL,
    type text NOT NULL,
    business_key text NOT NULL,
    status text NOT NULL,
    current_step text NOT NULL,
    CONSTRAINT workflow_business_key CHECK ((instance_id = business_key)),
    CONSTRAINT workflow_status CHECK ((status = ANY (ARRAY['running'::text, 'waiting'::text, 'completed'::text, 'failed'::text, 'compensating'::text, 'compensated'::text])))
);
CREATE TABLE public.workflow_step (
    id uuid DEFAULT uuidv7() NOT NULL,
    org_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    instance_id text NOT NULL,
    name text NOT NULL,
    output jsonb NOT NULL
);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.account
    ADD CONSTRAINT account_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.archive_import
    ADD CONSTRAINT archive_import_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.archive_import
    ADD CONSTRAINT archive_import_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.archive_key
    ADD CONSTRAINT archive_key_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.archive_key
    ADD CONSTRAINT archive_key_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.asset
    ADD CONSTRAINT asset_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.asset
    ADD CONSTRAINT asset_org_id_key_unique UNIQUE (org_id, key);
ALTER TABLE ONLY public.asset
    ADD CONSTRAINT asset_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.audit_anchor
    ADD CONSTRAINT audit_anchor_org_id_day_stream_unique UNIQUE (org_id, day, stream);
ALTER TABLE ONLY public.audit_anchor
    ADD CONSTRAINT audit_anchor_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_org_id_chain_seq_unique UNIQUE (org_id, chain_seq);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.barcode_mapping
    ADD CONSTRAINT barcode_mapping_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.barcode_mapping
    ADD CONSTRAINT barcode_mapping_org_id_prefix_unique UNIQUE (org_id, prefix);
ALTER TABLE ONLY public.barcode_mapping
    ADD CONSTRAINT barcode_mapping_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.box_move
    ADD CONSTRAINT box_move_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.box_move
    ADD CONSTRAINT box_move_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.branch_fulfilment
    ADD CONSTRAINT branch_fulfilment_branch UNIQUE (org_id, branch_id);
ALTER TABLE ONLY public.branch_fulfilment
    ADD CONSTRAINT branch_fulfilment_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.branch_fulfilment
    ADD CONSTRAINT branch_fulfilment_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.branch
    ADD CONSTRAINT branch_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.branch
    ADD CONSTRAINT branch_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.cashier_pin
    ADD CONSTRAINT cashier_pin_org_id_user_id_key UNIQUE (org_id, user_id);
ALTER TABLE ONLY public.cashier_pin
    ADD CONSTRAINT cashier_pin_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_token_hash_key UNIQUE (token_hash);
ALTER TABLE ONLY public.category
    ADD CONSTRAINT category_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.category
    ADD CONSTRAINT category_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.cloud_move
    ADD CONSTRAINT cloud_move_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.cloud_move
    ADD CONSTRAINT cloud_move_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_customer_id_period_unique UNIQUE (org_id, customer_id, period);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_hold_id_unique UNIQUE (org_id, hold_id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.customer
    ADD CONSTRAINT customer_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.customer
    ADD CONSTRAINT customer_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.device_audit
    ADD CONSTRAINT device_audit_org_id_stream_id_chain_seq_unique UNIQUE (org_id, stream_id, chain_seq);
ALTER TABLE ONLY public.device_audit
    ADD CONSTRAINT device_audit_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.device_credential
    ADD CONSTRAINT device_credential_org_id_device_id_key UNIQUE (org_id, device_id);
ALTER TABLE ONLY public.device_credential
    ADD CONSTRAINT device_credential_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.device_credential
    ADD CONSTRAINT device_credential_token_hash_key UNIQUE (token_hash);
ALTER TABLE ONLY public.device_enrollment
    ADD CONSTRAINT device_enrollment_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.device
    ADD CONSTRAINT device_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.device
    ADD CONSTRAINT device_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.enrollment_attempt
    ADD CONSTRAINT enrollment_attempt_org_id_key UNIQUE (org_id);
ALTER TABLE ONLY public.enrollment_attempt
    ADD CONSTRAINT enrollment_attempt_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.export_job
    ADD CONSTRAINT export_job_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.export_job
    ADD CONSTRAINT export_job_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.fiscal_archive
    ADD CONSTRAINT fiscal_archive_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.fiscal_archive
    ADD CONSTRAINT fiscal_archive_org_id_store_id_hour_unique UNIQUE (org_id, store_id, hour);
ALTER TABLE ONLY public.fiscal_archive
    ADD CONSTRAINT fiscal_archive_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_adjustment_credit_id_unique UNIQUE (org_id, adjustment_credit_id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_adjustment_invoice_id_unique UNIQUE (org_id, adjustment_invoice_id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_order_id_unique UNIQUE (org_id, order_id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_order_refund_id_unique UNIQUE (org_id, order_refund_id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_refund_id_unique UNIQUE (org_id, refund_id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_sale_id_unique UNIQUE (org_id, sale_id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT invitation_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT invoice_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT invoice_org_id_period_start_unique UNIQUE (org_id, period_start);
ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT invoice_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT invoice_reference_unique UNIQUE (reference);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_reverses UNIQUE (org_id, reverses_id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_source UNIQUE (org_id, source, source_id);
ALTER TABLE ONLY public.journal_line
    ADD CONSTRAINT journal_line_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.journal_line
    ADD CONSTRAINT journal_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.kyb_case
    ADD CONSTRAINT kyb_case_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.kyb_case
    ADD CONSTRAINT kyb_case_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.ledger_account
    ADD CONSTRAINT ledger_account_code UNIQUE (org_id, code);
ALTER TABLE ONLY public.ledger_account
    ADD CONSTRAINT ledger_account_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.ledger_account
    ADD CONSTRAINT ledger_account_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.ledger_account
    ADD CONSTRAINT ledger_account_system UNIQUE (org_id, system_key);
ALTER TABLE ONLY public.licence_purchase
    ADD CONSTRAINT licence_purchase_licence_id_unique UNIQUE (licence_id);
ALTER TABLE ONLY public.licence_purchase
    ADD CONSTRAINT licence_purchase_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.licence_purchase
    ADD CONSTRAINT licence_purchase_reference_unique UNIQUE (reference);
ALTER TABLE ONLY public.licence_purchase
    ADD CONSTRAINT licence_purchase_renews_licence_id_renews_until_unique UNIQUE (renews_licence_id, renews_until);
ALTER TABLE ONLY public.licence_revocation
    ADD CONSTRAINT licence_revocation_pkey PRIMARY KEY (licence_id);
ALTER TABLE ONLY public.licence_revocation
    ADD CONSTRAINT licence_revocation_replaced_by_unique UNIQUE (replaced_by);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_hold_id_unique UNIQUE (org_id, hold_id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.loyalty_tier
    ADD CONSTRAINT loyalty_tier_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.loyalty_tier
    ADD CONSTRAINT loyalty_tier_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.member_branch
    ADD CONSTRAINT member_branch_org_id_member_id_branch_id_unique UNIQUE (org_id, member_id, branch_id);
ALTER TABLE ONLY public.member_branch
    ADD CONSTRAINT member_branch_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_org_id_organization_id_user_id_unique UNIQUE (org_id, organization_id, user_id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.onboarding
    ADD CONSTRAINT onboarding_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.onboarding
    ADD CONSTRAINT onboarding_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.online_availability
    ADD CONSTRAINT online_availability_org_id_branch_id_product_id_pk PRIMARY KEY (org_id, branch_id, product_id);
ALTER TABLE ONLY public.online_order_adjustment
    ADD CONSTRAINT online_order_adjustment_order UNIQUE (org_id, order_id);
ALTER TABLE ONLY public.online_order_adjustment
    ADD CONSTRAINT online_order_adjustment_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.online_order_adjustment
    ADD CONSTRAINT online_order_adjustment_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_cursor UNIQUE (org_id, store_id, inbox_cursor);
ALTER TABLE ONLY public.online_order_event
    ADD CONSTRAINT online_order_event_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.online_order_event
    ADD CONSTRAINT online_order_event_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.online_order_event
    ADD CONSTRAINT online_order_event_status UNIQUE (org_id, order_id, status);
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_org_id_order_id_position_unique UNIQUE (org_id, order_id, "position");
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_line UNIQUE (org_id, order_id, line_id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_receipt UNIQUE (org_id, receipt_number);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_token UNIQUE (view_token_digest);
ALTER TABLE ONLY public.order_payment
    ADD CONSTRAINT order_payment_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.order_payment
    ADD CONSTRAINT order_payment_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.order_refund
    ADD CONSTRAINT order_refund_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.order_refund
    ADD CONSTRAINT order_refund_payment UNIQUE (org_id, order_payment_id, reason);
ALTER TABLE ONLY public.order_refund
    ADD CONSTRAINT order_refund_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.order_report_line
    ADD CONSTRAINT order_report_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.order_review
    ADD CONSTRAINT order_review_order UNIQUE (org_id, order_id);
ALTER TABLE ONLY public.order_review
    ADD CONSTRAINT order_review_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.order_review
    ADD CONSTRAINT order_review_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.org
    ADD CONSTRAINT org_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.org
    ADD CONSTRAINT org_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.org
    ADD CONSTRAINT org_slug_unique UNIQUE (slug);
ALTER TABLE ONLY public.payment_event
    ADD CONSTRAINT payment_event_org_id_provider_key_unique UNIQUE (org_id, provider, key);
ALTER TABLE ONLY public.payment_event
    ADD CONSTRAINT payment_event_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_org_id_reference_unique UNIQUE (org_id, reference);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.payment_refund
    ADD CONSTRAINT payment_refund_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.payment_refund
    ADD CONSTRAINT payment_refund_org_id_refund_id_payment_id_unique UNIQUE (org_id, refund_id, payment_id);
ALTER TABLE ONLY public.payment_refund
    ADD CONSTRAINT payment_refund_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.permission
    ADD CONSTRAINT permission_org_id_code_unique UNIQUE (org_id, code);
ALTER TABLE ONLY public.permission
    ADD CONSTRAINT permission_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.permission
    ADD CONSTRAINT permission_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.price
    ADD CONSTRAINT price_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.price
    ADD CONSTRAINT price_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.product_barcode
    ADD CONSTRAINT product_barcode_org_id_code_unique UNIQUE (org_id, code);
ALTER TABLE ONLY public.product_barcode
    ADD CONSTRAINT product_barcode_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.product_barcode
    ADD CONSTRAINT product_barcode_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.product_import
    ADD CONSTRAINT product_import_asset UNIQUE (org_id, asset_id);
ALTER TABLE ONLY public.product_import
    ADD CONSTRAINT product_import_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.product_import
    ADD CONSTRAINT product_import_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_sku_unique UNIQUE (org_id, sku);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.receipt_block
    ADD CONSTRAINT receipt_block_device_id_start_key UNIQUE (device_id, start);
ALTER TABLE ONLY public.receipt_block
    ADD CONSTRAINT receipt_block_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.receipt_email
    ADD CONSTRAINT receipt_email_org_id_request_key_unique UNIQUE (org_id, request_key);
ALTER TABLE ONLY public.receipt_email
    ADD CONSTRAINT receipt_email_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_credit_note_unique UNIQUE (org_id, credit_note_number);
ALTER TABLE ONLY public.refund_line
    ADD CONSTRAINT refund_line_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.refund_line
    ADD CONSTRAINT refund_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.registration_audit_log
    ADD CONSTRAINT registration_audit_log_org_id_chain_seq_unique UNIQUE (org_id, chain_seq);
ALTER TABLE ONLY public.registration_audit_log
    ADD CONSTRAINT registration_audit_log_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.registration_request
    ADD CONSTRAINT registration_request_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.registration_workflow_run
    ADD CONSTRAINT registration_workflow_run_org_id_instance_id_unique UNIQUE (org_id, instance_id);
ALTER TABLE ONLY public.registration_workflow_run
    ADD CONSTRAINT registration_workflow_run_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.registration_workflow_step
    ADD CONSTRAINT registration_workflow_step_org_id_instance_id_name_unique UNIQUE (org_id, instance_id, name);
ALTER TABLE ONLY public.registration_workflow_step
    ADD CONSTRAINT registration_workflow_step_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.relay_box
    ADD CONSTRAINT relay_box_licence_id_unique UNIQUE (licence_id);
ALTER TABLE ONLY public.relay_box
    ADD CONSTRAINT relay_box_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.relay_customer
    ADD CONSTRAINT relay_customer_org_id_id_pk PRIMARY KEY (org_id, id);
ALTER TABLE ONLY public.relay_nonce
    ADD CONSTRAINT relay_nonce_licence_id_digest_pk PRIMARY KEY (licence_id, digest);
ALTER TABLE ONLY public.relay_published
    ADD CONSTRAINT relay_published_org_id_entity_entity_id_pk PRIMARY KEY (org_id, entity, entity_id);
ALTER TABLE ONLY public.relay_receipt
    ADD CONSTRAINT relay_receipt_org_id_id_pk PRIMARY KEY (org_id, id);
ALTER TABLE ONLY public.reorder_point
    ADD CONSTRAINT reorder_point_org_id_branch_id_product_id_unique UNIQUE (org_id, branch_id, product_id);
ALTER TABLE ONLY public.reorder_point
    ADD CONSTRAINT reorder_point_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.reorder_point
    ADD CONSTRAINT reorder_point_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.report_product
    ADD CONSTRAINT report_product_org_id_store_id_day_branch_id_product_id_unique UNIQUE (org_id, store_id, day, branch_id, product_id);
ALTER TABLE ONLY public.report_product
    ADD CONSTRAINT report_product_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.report_sales
    ADD CONSTRAINT report_sales_org_id_store_id_day_branch_id_hour_cashier_id_uniq UNIQUE NULLS NOT DISTINCT (org_id, store_id, day, branch_id, hour, cashier_id);
ALTER TABLE ONLY public.report_sales
    ADD CONSTRAINT report_sales_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.report_tender
    ADD CONSTRAINT report_tender_org_id_store_id_day_branch_id_kind_unique UNIQUE (org_id, store_id, day, branch_id, kind);
ALTER TABLE ONLY public.report_tender
    ADD CONSTRAINT report_tender_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.role
    ADD CONSTRAINT role_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.role_permission
    ADD CONSTRAINT role_permission_org_id_role_id_permission_id_unique UNIQUE (org_id, role_id, permission_id);
ALTER TABLE ONLY public.role_permission
    ADD CONSTRAINT role_permission_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.role
    ADD CONSTRAINT role_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_device_id_local_id_unique UNIQUE (device_id, local_id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_store_id_store_sequence_unique UNIQUE (org_id, store_id, store_sequence);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_hold_id_unique UNIQUE (org_id, hold_id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_payment_id_unique UNIQUE (org_id, payment_id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_sale_id_position_unique UNIQUE (org_id, sale_id, "position");
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.session_key
    ADD CONSTRAINT session_key_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.session_key
    ADD CONSTRAINT session_key_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.session
    ADD CONSTRAINT session_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.session
    ADD CONSTRAINT session_token_key UNIQUE (token);
ALTER TABLE ONLY public.settlement_line
    ADD CONSTRAINT settlement_line_org_id_settlement_id_payment_id_unique UNIQUE (org_id, settlement_id, payment_id);
ALTER TABLE ONLY public.settlement_line
    ADD CONSTRAINT settlement_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.settlement
    ADD CONSTRAINT settlement_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.settlement
    ADD CONSTRAINT settlement_org_id_provider_provider_id_unique UNIQUE (org_id, provider, provider_id);
ALTER TABLE ONLY public.settlement
    ADD CONSTRAINT settlement_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shift_movement
    ADD CONSTRAINT shift_movement_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shift_tender
    ADD CONSTRAINT shift_tender_org_id_shift_id_tender_unique UNIQUE (org_id, shift_id, tender);
ALTER TABLE ONLY public.shift_tender
    ADD CONSTRAINT shift_tender_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shop_account
    ADD CONSTRAINT shop_account_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.shop_account
    ADD CONSTRAINT shop_account_phone UNIQUE (org_id, phone);
ALTER TABLE ONLY public.shop_account
    ADD CONSTRAINT shop_account_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shop_address
    ADD CONSTRAINT shop_address_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.shop_address
    ADD CONSTRAINT shop_address_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shop_login
    ADD CONSTRAINT shop_login_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.shop_login
    ADD CONSTRAINT shop_login_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shop_session
    ADD CONSTRAINT shop_session_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.shop_session
    ADD CONSTRAINT shop_session_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.shop_session
    ADD CONSTRAINT shop_session_token UNIQUE (token_digest);
ALTER TABLE ONLY public.shopper_meta
    ADD CONSTRAINT shopper_meta_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_period UNIQUE (org_id, customer_id, period_from, period_to, channel);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.statement_link
    ADD CONSTRAINT statement_link_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.statement_link
    ADD CONSTRAINT statement_link_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.stock_alert
    ADD CONSTRAINT stock_alert_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.stock_alert
    ADD CONSTRAINT stock_alert_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_line UNIQUE (org_id, order_id, product_id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_org_id_take_id_product_id_unique UNIQUE (org_id, take_id, product_id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.store_change
    ADD CONSTRAINT store_change_org_id_store_id_seq_pk PRIMARY KEY (org_id, store_id, seq);
ALTER TABLE ONLY public.store_day
    ADD CONSTRAINT store_day_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.store_day
    ADD CONSTRAINT store_day_org_id_store_id_day_unique UNIQUE (org_id, store_id, day);
ALTER TABLE ONLY public.store_day
    ADD CONSTRAINT store_day_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.store
    ADD CONSTRAINT store_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.store
    ADD CONSTRAINT store_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT subscription_org_id_unique UNIQUE (org_id);
ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT subscription_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.supplier
    ADD CONSTRAINT supplier_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.supplier
    ADD CONSTRAINT supplier_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.tax_class
    ADD CONSTRAINT tax_class_org_id_code_unique UNIQUE (org_id, code);
ALTER TABLE ONLY public.tax_class
    ADD CONSTRAINT tax_class_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.tax_class
    ADD CONSTRAINT tax_class_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.tax_rule
    ADD CONSTRAINT tax_rule_org_id_effective_from_unique UNIQUE (org_id, effective_from);
ALTER TABLE ONLY public.tax_rule
    ADD CONSTRAINT tax_rule_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.tax_rule
    ADD CONSTRAINT tax_rule_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_org_id_customer_id_from_tier_id_effective_on_unique UNIQUE (org_id, customer_id, from_tier_id, effective_on);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public."user"
    ADD CONSTRAINT user_org_id_email_unique UNIQUE (org_id, email);
ALTER TABLE ONLY public."user"
    ADD CONSTRAINT user_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public."user"
    ADD CONSTRAINT user_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.vat_return
    ADD CONSTRAINT vat_return_org_id_id_unique UNIQUE (org_id, id);
ALTER TABLE ONLY public.vat_return
    ADD CONSTRAINT vat_return_org_id_period_unique UNIQUE (org_id, period);
ALTER TABLE ONLY public.vat_return
    ADD CONSTRAINT vat_return_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.verification
    ADD CONSTRAINT verification_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.workflow_run
    ADD CONSTRAINT workflow_run_org_id_instance_id_unique UNIQUE (org_id, instance_id);
ALTER TABLE ONLY public.workflow_run
    ADD CONSTRAINT workflow_run_pkey PRIMARY KEY (id);
ALTER TABLE ONLY public.workflow_step
    ADD CONSTRAINT workflow_step_org_id_instance_id_name_unique UNIQUE (org_id, instance_id, name);
ALTER TABLE ONLY public.workflow_step
    ADD CONSTRAINT workflow_step_pkey PRIMARY KEY (id);
CREATE INDEX account_hold_customer ON public.account_hold USING btree (org_id, customer_id, status);
CREATE INDEX approval_request_status ON public.approval_request USING btree (org_id, status);
CREATE INDEX audit_anchor_stream ON public.audit_anchor USING btree (org_id, stream, chain_seq);
CREATE INDEX audit_log_actor ON public.audit_log USING btree (org_id, actor_id);
CREATE INDEX audit_log_command ON public.audit_log USING btree (org_id, command);
CREATE INDEX audit_log_device ON public.audit_log USING btree (org_id, device_id);
CREATE INDEX audit_log_entity ON public.audit_log USING btree (org_id, entity, entity_id);
CREATE INDEX audit_log_viewer ON public.audit_log USING btree (org_id, id);
CREATE UNIQUE INDEX branch_org_code_unique ON public.branch USING btree (org_id, code) WHERE (code <> ''::text);
CREATE UNIQUE INDEX category_org_name_parent ON public.category USING btree (org_id, lower(name), COALESCE(parent_id, org_id));
CREATE INDEX credit_entry_customer ON public.credit_entry USING btree (org_id, customer_id, occurred_at);
CREATE INDEX customer_name ON public.customer USING btree (org_id, lower(name));
CREATE INDEX customer_phone ON public.customer USING btree (org_id, phone);
CREATE INDEX device_audit_actor ON public.device_audit USING btree (org_id, actor_id);
CREATE INDEX device_audit_command ON public.device_audit USING btree (org_id, command);
CREATE INDEX device_audit_entity ON public.device_audit USING btree (org_id, entity, entity_id);
CREATE INDEX device_audit_viewer ON public.device_audit USING btree (org_id, id);
CREATE UNIQUE INDEX device_branch_code_unique ON public.device USING btree (branch_id, code) WHERE (code <> ''::text);
CREATE INDEX fiscal_doc_store_status ON public.fiscal_doc USING btree (org_id, store_id, status);
CREATE INDEX fiscal_doc_unarchived ON public.fiscal_doc USING btree (org_id, store_id, accepted_at) WHERE (archive_id IS NULL);
CREATE INDEX journal_entry_posted ON public.journal_entry USING btree (org_id, posted_on);
CREATE INDEX journal_line_account ON public.journal_line USING btree (org_id, account_id, posted_on);
CREATE INDEX journal_line_entry ON public.journal_line USING btree (org_id, entry_id);
CREATE UNIQUE INDEX kyc_case_open_customer ON public.kyc_case USING btree (org_id, customer_id) WHERE ((customer_id IS NOT NULL) AND (status = ANY (ARRAY['otp_sent'::text, 'id_needed'::text, 'review'::text])));
CREATE UNIQUE INDEX kyc_case_open_member ON public.kyc_case USING btree (org_id, member_id) WHERE ((member_id IS NOT NULL) AND (status = ANY (ARRAY['otp_sent'::text, 'id_needed'::text, 'review'::text])));
CREATE INDEX loyalty_entry_customer ON public.loyalty_entry USING btree (org_id, customer_id, occurred_at);
CREATE UNIQUE INDEX loyalty_entry_earn_sale ON public.loyalty_entry USING btree (org_id, sale_id) WHERE (reason = 'earn'::text);
CREATE UNIQUE INDEX loyalty_entry_expire_lot ON public.loyalty_entry USING btree (org_id, lot_id) WHERE (reason = 'expire'::text);
CREATE INDEX member_org_id_deactivated_at_idx ON public.member USING btree (org_id, deactivated_at);
CREATE INDEX online_order_slot ON public.online_order USING btree (org_id, branch_id, slot_start);
CREATE UNIQUE INDEX order_payment_open ON public.order_payment USING btree (org_id, order_id) WHERE (status = ANY (ARRAY['pending'::text, 'otp'::text]));
CREATE INDEX order_report_line_day ON public.order_report_line USING btree (org_id, store_id, occurred_at);
CREATE INDEX price_org_id_product_id_branch_id_valid_from_index ON public.price USING btree (org_id, product_id, branch_id, valid_from DESC NULLS LAST);
CREATE INDEX product_barcode_org_id_product_id_index ON public.product_barcode USING btree (org_id, product_id);
CREATE INDEX refund_line_original ON public.refund_line USING btree (org_id, original_line_id);
CREATE INDEX refund_occurred ON public.refund USING btree (org_id, occurred_at);
CREATE INDEX refund_sale ON public.refund USING btree (org_id, original_sale_id);
CREATE INDEX registration_request_email_index ON public.registration_request USING btree (email);
CREATE INDEX registration_workflow_step_org_id_instance_id_index ON public.registration_workflow_step USING btree (org_id, instance_id);
CREATE INDEX relay_customer_phone ON public.relay_customer USING btree (org_id, phone);
CREATE INDEX report_product_day ON public.report_product USING btree (org_id, day);
CREATE INDEX report_sales_day ON public.report_sales USING btree (org_id, day);
CREATE INDEX report_tender_day ON public.report_tender USING btree (org_id, day);
CREATE UNIQUE INDEX role_org_id_name_active ON public.role USING btree (org_id, name) WHERE (archived_at IS NULL);
CREATE INDEX sale_customer ON public.sale USING btree (org_id, customer_id);
CREATE INDEX sale_line_sale ON public.sale_line USING btree (org_id, sale_id);
CREATE INDEX sale_occurred ON public.sale USING btree (org_id, occurred_at);
CREATE UNIQUE INDEX sale_receipt_unique ON public.sale USING btree (org_id, receipt_number);
CREATE INDEX settlement_line_payment ON public.settlement_line USING btree (org_id, payment_id);
CREATE INDEX shift_closed ON public.shift USING btree (org_id, closed_at);
CREATE INDEX shift_movement_shift ON public.shift_movement USING btree (org_id, shift_id);
CREATE UNIQUE INDEX shop_address_default ON public.shop_address USING btree (org_id, account_id) WHERE is_default;
CREATE UNIQUE INDEX stock_alert_open ON public.stock_alert USING btree (org_id, branch_id, product_id) WHERE (cleared_at IS NULL);
CREATE INDEX stock_document_kind ON public.stock_document USING btree (org_id, branch_id, kind, occurred_at);
CREATE INDEX stock_hold_active ON public.stock_hold USING btree (org_id, branch_id, product_id) WHERE (released_at IS NULL);
CREATE INDEX stock_hold_expiry ON public.stock_hold USING btree (org_id, branch_id, expires_at) WHERE (released_at IS NULL);
CREATE INDEX stock_movement_order ON public.stock_movement USING btree (org_id, order_id);
CREATE INDEX stock_movement_product ON public.stock_movement USING btree (org_id, branch_id, product_id, occurred_at);
CREATE INDEX stock_movement_sale ON public.stock_movement USING btree (org_id, sale_id);
CREATE UNIQUE INDEX stock_take_open ON public.stock_take USING btree (org_id, branch_id) WHERE (status = 'open'::text);
CREATE INDEX store_day_rolled ON public.store_day USING btree (org_id, day);
CREATE UNIQUE INDEX supplier_org_name ON public.supplier USING btree (org_id, lower(name));
CREATE INDEX workflow_step_org_id_instance_id_index ON public.workflow_step USING btree (org_id, instance_id);
CREATE TRIGGER audit_anchor_append_only BEFORE DELETE OR UPDATE ON public.audit_anchor FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER audit_anchor_no_truncate BEFORE TRUNCATE ON public.audit_anchor FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER audit_log_append_only BEFORE DELETE OR UPDATE ON public.audit_log FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER audit_log_no_truncate BEFORE TRUNCATE ON public.audit_log FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER audit_log_require_hash BEFORE INSERT ON public.audit_log FOR EACH ROW EXECUTE FUNCTION public.shopper_require_audit_hash();
CREATE TRIGGER branch_code BEFORE INSERT ON public.branch FOR EACH ROW EXECUTE FUNCTION public.assign_branch_code();
CREATE TRIGGER credit_entry_append_only BEFORE DELETE OR UPDATE ON public.credit_entry FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER credit_entry_no_truncate BEFORE TRUNCATE ON public.credit_entry FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER device_audit_append_only BEFORE DELETE OR UPDATE ON public.device_audit FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER device_audit_no_truncate BEFORE TRUNCATE ON public.device_audit FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER device_code BEFORE INSERT ON public.device FOR EACH ROW EXECUTE FUNCTION public.assign_device_code();
CREATE TRIGGER journal_entry_append_only BEFORE DELETE OR UPDATE ON public.journal_entry FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE CONSTRAINT TRIGGER journal_entry_balanced AFTER INSERT ON public.journal_entry DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.shopper_check_entry_balance();
CREATE TRIGGER journal_entry_no_truncate BEFORE TRUNCATE ON public.journal_entry FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER journal_line_append_only BEFORE DELETE OR UPDATE ON public.journal_line FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE CONSTRAINT TRIGGER journal_line_balanced AFTER INSERT ON public.journal_line DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.shopper_check_line_balance();
CREATE TRIGGER journal_line_no_truncate BEFORE TRUNCATE ON public.journal_line FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER loyalty_entry_append_only BEFORE DELETE OR UPDATE ON public.loyalty_entry FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER loyalty_entry_no_truncate BEFORE TRUNCATE ON public.loyalty_entry FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER org_seed_ledger AFTER INSERT ON public.org FOR EACH ROW EXECUTE FUNCTION public.shopper_seed_org_ledger();
CREATE TRIGGER price_append_only BEFORE DELETE OR UPDATE ON public.price FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER price_no_truncate BEFORE TRUNCATE ON public.price FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER registration_audit_log_append_only BEFORE DELETE OR UPDATE ON public.registration_audit_log FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER registration_audit_log_no_truncate BEFORE TRUNCATE ON public.registration_audit_log FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER registration_workflow_step_append_only BEFORE DELETE OR UPDATE ON public.registration_workflow_step FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER registration_workflow_step_no_truncate BEFORE TRUNCATE ON public.registration_workflow_step FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.branch_fulfilment FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.category FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.online_availability FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.price FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.product FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.product_barcode FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER relay_lock BEFORE INSERT OR DELETE OR UPDATE ON public.tax_class FOR EACH ROW EXECUTE FUNCTION public.shopper_relay_lock();
CREATE TRIGGER sale_immutable BEFORE DELETE OR UPDATE ON public.sale FOR EACH ROW EXECUTE FUNCTION public.shopper_preserve_sale();
CREATE TRIGGER sale_line_immutable BEFORE DELETE OR UPDATE ON public.sale_line FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER shopper_meta_append_only BEFORE DELETE OR UPDATE ON public.shopper_meta FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER store_change_immutable BEFORE DELETE OR UPDATE ON public.store_change FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.branch FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.device FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.org FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.permission FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.role FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.role_permission FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.store FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.tax_class FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.tax_rule FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public."user" FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at BEFORE UPDATE ON public.workflow_run FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_account BEFORE UPDATE ON public.account FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_category BEFORE UPDATE ON public.category FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_invitation BEFORE UPDATE ON public.invitation FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_member BEFORE UPDATE ON public.member FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_price BEFORE UPDATE ON public.price FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_product BEFORE UPDATE ON public.product FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_product_barcode BEFORE UPDATE ON public.product_barcode FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_product_import BEFORE UPDATE ON public.product_import FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_registration_request BEFORE UPDATE ON public.registration_request FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_registration_workflow_run BEFORE UPDATE ON public.registration_workflow_run FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_session BEFORE UPDATE ON public.session FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_supplier BEFORE UPDATE ON public.supplier FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER touch_updated_at_verification BEFORE UPDATE ON public.verification FOR EACH ROW EXECUTE FUNCTION public.shopper_touch_updated_at();
CREATE TRIGGER workflow_step_append_only BEFORE DELETE OR UPDATE ON public.workflow_step FOR EACH ROW EXECUTE FUNCTION public.shopper_reject_history_change();
CREATE TRIGGER workflow_step_no_truncate BEFORE TRUNCATE ON public.workflow_step FOR EACH STATEMENT EXECUTE FUNCTION public.shopper_reject_history_change();
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_cashier_id_user_org_id_id_fk FOREIGN KEY (org_id, cashier_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.account_hold
    ADD CONSTRAINT account_hold_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.account
    ADD CONSTRAINT account_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.account
    ADD CONSTRAINT account_org_id_user_id_fkey FOREIGN KEY (org_id, user_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_org_id_decided_by_user_org_id_id_fk FOREIGN KEY (org_id, decided_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.approval_request
    ADD CONSTRAINT approval_request_org_id_requested_by_user_org_id_id_fk FOREIGN KEY (org_id, requested_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.archive_key
    ADD CONSTRAINT archive_key_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.asset
    ADD CONSTRAINT asset_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.asset
    ADD CONSTRAINT asset_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.audit_anchor
    ADD CONSTRAINT audit_anchor_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_org_id_approver_id_user_org_id_id_fk FOREIGN KEY (org_id, approver_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.audit_log
    ADD CONSTRAINT audit_log_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.barcode_mapping
    ADD CONSTRAINT barcode_mapping_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.box_move
    ADD CONSTRAINT box_move_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.branch_fulfilment
    ADD CONSTRAINT branch_fulfilment_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.branch_fulfilment
    ADD CONSTRAINT branch_fulfilment_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.branch
    ADD CONSTRAINT branch_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.branch
    ADD CONSTRAINT branch_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.cashier_pin
    ADD CONSTRAINT cashier_pin_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.cashier_pin
    ADD CONSTRAINT cashier_pin_org_id_user_id_fkey FOREIGN KEY (org_id, user_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_branch_id_fkey FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_device_id_fkey FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_parent_session_id_cashier_session_org_id FOREIGN KEY (org_id, parent_session_id) REFERENCES public.cashier_session(org_id, id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_role_id_fkey FOREIGN KEY (org_id, role_id) REFERENCES public.role(org_id, id);
ALTER TABLE ONLY public.cashier_session
    ADD CONSTRAINT cashier_session_org_id_user_id_fkey FOREIGN KEY (org_id, user_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.category
    ADD CONSTRAINT category_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.category
    ADD CONSTRAINT category_org_id_parent_id_category_org_id_id_fk FOREIGN KEY (org_id, parent_id) REFERENCES public.category(org_id, id);
ALTER TABLE ONLY public.cloud_move
    ADD CONSTRAINT cloud_move_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_hold_id_account_hold_org_id_id_fk FOREIGN KEY (org_id, hold_id) REFERENCES public.account_hold(org_id, id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_refund_id_refund_org_id_id_fk FOREIGN KEY (org_id, refund_id) REFERENCES public.refund(org_id, id);
ALTER TABLE ONLY public.credit_entry
    ADD CONSTRAINT credit_entry_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.customer
    ADD CONSTRAINT customer_org_id_created_device_id_device_org_id_id_fk FOREIGN KEY (org_id, created_device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.customer
    ADD CONSTRAINT customer_org_id_merged_into_id_customer_org_id_id_fk FOREIGN KEY (org_id, merged_into_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.customer
    ADD CONSTRAINT customer_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.device_audit
    ADD CONSTRAINT device_audit_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.device_audit
    ADD CONSTRAINT device_audit_org_id_stream_id_device_org_id_id_fk FOREIGN KEY (org_id, stream_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.device_credential
    ADD CONSTRAINT device_credential_org_id_device_id_fkey FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.device_credential
    ADD CONSTRAINT device_credential_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.device_enrollment
    ADD CONSTRAINT device_enrollment_org_id_branch_id_fkey FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.device_enrollment
    ADD CONSTRAINT device_enrollment_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.device
    ADD CONSTRAINT device_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.device
    ADD CONSTRAINT device_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.enrollment_attempt
    ADD CONSTRAINT enrollment_attempt_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.export_job
    ADD CONSTRAINT export_job_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.export_job
    ADD CONSTRAINT export_job_org_id_requested_by_user_org_id_id_fk FOREIGN KEY (org_id, requested_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.fiscal_archive
    ADD CONSTRAINT fiscal_archive_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.fiscal_archive
    ADD CONSTRAINT fiscal_archive_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_adjustment_credit_id_online_order_adjustment_ FOREIGN KEY (org_id, adjustment_credit_id) REFERENCES public.online_order_adjustment(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_adjustment_invoice_id_online_order_adjustment FOREIGN KEY (org_id, adjustment_invoice_id) REFERENCES public.online_order_adjustment(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_archive_id_fiscal_archive_org_id_id_fk FOREIGN KEY (org_id, archive_id) REFERENCES public.fiscal_archive(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_order_refund_id_order_refund_org_id_id_fk FOREIGN KEY (org_id, order_refund_id) REFERENCES public.order_refund(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_refund_id_refund_org_id_id_fk FOREIGN KEY (org_id, refund_id) REFERENCES public.refund(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.fiscal_doc
    ADD CONSTRAINT fiscal_doc_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT invitation_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT invitation_org_id_inviter_id_fkey FOREIGN KEY (org_id, inviter_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT invitation_org_id_organization_id_fkey FOREIGN KEY (org_id, organization_id) REFERENCES public.org(org_id, id);
ALTER TABLE ONLY public.invitation
    ADD CONSTRAINT invitation_org_id_role_id_role_org_id_id_fk FOREIGN KEY (org_id, role_id) REFERENCES public.role(org_id, id);
ALTER TABLE ONLY public.invoice
    ADD CONSTRAINT invoice_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.journal_entry
    ADD CONSTRAINT journal_entry_org_id_reverses_id_journal_entry_org_id_id_fk FOREIGN KEY (org_id, reverses_id) REFERENCES public.journal_entry(org_id, id);
ALTER TABLE ONLY public.journal_line
    ADD CONSTRAINT journal_line_org_id_account_id_ledger_account_org_id_id_fk FOREIGN KEY (org_id, account_id) REFERENCES public.ledger_account(org_id, id);
ALTER TABLE ONLY public.journal_line
    ADD CONSTRAINT journal_line_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.journal_line
    ADD CONSTRAINT journal_line_org_id_entry_id_journal_entry_org_id_id_fk FOREIGN KEY (org_id, entry_id) REFERENCES public.journal_entry(org_id, id);
ALTER TABLE ONLY public.journal_line
    ADD CONSTRAINT journal_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.kyb_case
    ADD CONSTRAINT kyb_case_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_approved_role_id_role_org_id_id_fk FOREIGN KEY (org_id, approved_role_id) REFERENCES public.role(org_id, id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_decided_by_user_org_id_id_fk FOREIGN KEY (org_id, decided_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_member_id_user_org_id_id_fk FOREIGN KEY (org_id, member_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_opened_by_user_org_id_id_fk FOREIGN KEY (org_id, opened_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.kyc_case
    ADD CONSTRAINT kyc_case_org_id_requested_role_id_role_org_id_id_fk FOREIGN KEY (org_id, requested_role_id) REFERENCES public.role(org_id, id);
ALTER TABLE ONLY public.ledger_account
    ADD CONSTRAINT ledger_account_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.licence_purchase
    ADD CONSTRAINT licence_purchase_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.licence_revocation
    ADD CONSTRAINT licence_revocation_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_hold_id_account_hold_org_id_id_fk FOREIGN KEY (org_id, hold_id) REFERENCES public.account_hold(org_id, id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_lot_id_loyalty_entry_org_id_id_fk FOREIGN KEY (org_id, lot_id) REFERENCES public.loyalty_entry(org_id, id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_refund_id_refund_org_id_id_fk FOREIGN KEY (org_id, refund_id) REFERENCES public.refund(org_id, id);
ALTER TABLE ONLY public.loyalty_entry
    ADD CONSTRAINT loyalty_entry_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.loyalty_tier
    ADD CONSTRAINT loyalty_tier_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.member_branch
    ADD CONSTRAINT member_branch_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.member_branch
    ADD CONSTRAINT member_branch_org_id_member_id_member_org_id_id_fk FOREIGN KEY (org_id, member_id) REFERENCES public.member(org_id, id) ON DELETE CASCADE;
ALTER TABLE ONLY public.member_branch
    ADD CONSTRAINT member_branch_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_org_id_organization_id_fkey FOREIGN KEY (org_id, organization_id) REFERENCES public.org(org_id, id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_org_id_role_id_fkey FOREIGN KEY (org_id, role_id) REFERENCES public.role(org_id, id);
ALTER TABLE ONLY public.member
    ADD CONSTRAINT member_org_id_user_id_fkey FOREIGN KEY (org_id, user_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.onboarding
    ADD CONSTRAINT onboarding_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_availability
    ADD CONSTRAINT online_availability_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.online_availability
    ADD CONSTRAINT online_availability_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_availability
    ADD CONSTRAINT online_availability_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.online_order_adjustment
    ADD CONSTRAINT online_order_adjustment_org_id_order_id_online_order_org_id_id_ FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.online_order_adjustment
    ADD CONSTRAINT online_order_adjustment_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_order_adjustment
    ADD CONSTRAINT online_order_adjustment_org_id_refund_id_order_refund_org_id_id FOREIGN KEY (org_id, refund_id) REFERENCES public.order_refund(org_id, id);
ALTER TABLE ONLY public.online_order_event
    ADD CONSTRAINT online_order_event_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.online_order_event
    ADD CONSTRAINT online_order_event_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_org_id_price_id_price_org_id_id_fk FOREIGN KEY (org_id, price_id) REFERENCES public.price(org_id, id);
ALTER TABLE ONLY public.online_order_line
    ADD CONSTRAINT online_order_line_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_receipt_asset_id_asset_org_id_id_fk FOREIGN KEY (org_id, receipt_asset_id) REFERENCES public.asset(org_id, id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_shop_account_id_shop_account_org_id_id_fk FOREIGN KEY (org_id, shop_account_id) REFERENCES public.shop_account(org_id, id);
ALTER TABLE ONLY public.online_order
    ADD CONSTRAINT online_order_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_org_id_line_id_online_order_line_org_id_id_fk FOREIGN KEY (org_id, line_id) REFERENCES public.online_order_line(org_id, id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.online_order_pick
    ADD CONSTRAINT online_order_pick_org_id_substitute_product_id_product_org_id_i FOREIGN KEY (org_id, substitute_product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.order_payment
    ADD CONSTRAINT order_payment_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.order_payment
    ADD CONSTRAINT order_payment_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.order_refund
    ADD CONSTRAINT order_refund_org_id_order_payment_id_order_payment_org_id_id_fk FOREIGN KEY (org_id, order_payment_id) REFERENCES public.order_payment(org_id, id);
ALTER TABLE ONLY public.order_refund
    ADD CONSTRAINT order_refund_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.order_report_line
    ADD CONSTRAINT order_report_line_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.order_report_line
    ADD CONSTRAINT order_report_line_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.order_report_line
    ADD CONSTRAINT order_report_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.order_report_line
    ADD CONSTRAINT order_report_line_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.order_review
    ADD CONSTRAINT order_review_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.order_review
    ADD CONSTRAINT order_review_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.payment_event
    ADD CONSTRAINT payment_event_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_org_id_cashier_id_user_org_id_id_fk FOREIGN KEY (org_id, cashier_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.payment
    ADD CONSTRAINT payment_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.payment_refund
    ADD CONSTRAINT payment_refund_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.payment_refund
    ADD CONSTRAINT payment_refund_org_id_payment_id_payment_org_id_id_fk FOREIGN KEY (org_id, payment_id) REFERENCES public.payment(org_id, id);
ALTER TABLE ONLY public.payment_refund
    ADD CONSTRAINT payment_refund_org_id_refund_id_refund_org_id_id_fk FOREIGN KEY (org_id, refund_id) REFERENCES public.refund(org_id, id);
ALTER TABLE ONLY public.permission
    ADD CONSTRAINT permission_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.price
    ADD CONSTRAINT price_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.price
    ADD CONSTRAINT price_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.price
    ADD CONSTRAINT price_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.product_barcode
    ADD CONSTRAINT product_barcode_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.product_barcode
    ADD CONSTRAINT product_barcode_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.product_import
    ADD CONSTRAINT product_import_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.product_import
    ADD CONSTRAINT product_import_org_id_asset_id_asset_org_id_id_fk FOREIGN KEY (org_id, asset_id) REFERENCES public.asset(org_id, id);
ALTER TABLE ONLY public.product_import
    ADD CONSTRAINT product_import_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_category_id_category_org_id_id_fk FOREIGN KEY (org_id, category_id) REFERENCES public.category(org_id, id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_image_asset_id_asset_org_id_id_fk FOREIGN KEY (org_id, image_asset_id) REFERENCES public.asset(org_id, id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_supplier_id_supplier_org_id_id_fk FOREIGN KEY (org_id, supplier_id) REFERENCES public.supplier(org_id, id);
ALTER TABLE ONLY public.product
    ADD CONSTRAINT product_org_id_tax_class_id_tax_class_org_id_id_fk FOREIGN KEY (org_id, tax_class_id) REFERENCES public.tax_class(org_id, id);
ALTER TABLE ONLY public.receipt_block
    ADD CONSTRAINT receipt_block_org_id_device_id_fkey FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.receipt_block
    ADD CONSTRAINT receipt_block_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.receipt_email
    ADD CONSTRAINT receipt_email_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.receipt_email
    ADD CONSTRAINT receipt_email_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.refund_line
    ADD CONSTRAINT refund_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.refund_line
    ADD CONSTRAINT refund_line_org_id_original_line_id_sale_line_org_id_id_fk FOREIGN KEY (org_id, original_line_id) REFERENCES public.sale_line(org_id, id);
ALTER TABLE ONLY public.refund_line
    ADD CONSTRAINT refund_line_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.refund_line
    ADD CONSTRAINT refund_line_org_id_refund_id_refund_org_id_id_fk FOREIGN KEY (org_id, refund_id) REFERENCES public.refund(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_approver_id_user_org_id_id_fk FOREIGN KEY (org_id, approver_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_cashier_id_user_org_id_id_fk FOREIGN KEY (org_id, cashier_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_original_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, original_sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_session_id_cashier_session_org_id_id_fk FOREIGN KEY (org_id, session_id) REFERENCES public.cashier_session(org_id, id);
ALTER TABLE ONLY public.refund
    ADD CONSTRAINT refund_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.registration_audit_log
    ADD CONSTRAINT registration_audit_log_org_id_registration_request_id_fk FOREIGN KEY (org_id) REFERENCES public.registration_request(id);
ALTER TABLE ONLY public.registration_workflow_run
    ADD CONSTRAINT registration_workflow_run_org_id_registration_request_id_fk FOREIGN KEY (org_id) REFERENCES public.registration_request(id);
ALTER TABLE ONLY public.registration_workflow_step
    ADD CONSTRAINT registration_workflow_step_org_id_instance_id_registration_work FOREIGN KEY (org_id, instance_id) REFERENCES public.registration_workflow_run(org_id, instance_id);
ALTER TABLE ONLY public.registration_workflow_step
    ADD CONSTRAINT registration_workflow_step_org_id_registration_request_id_fk FOREIGN KEY (org_id) REFERENCES public.registration_request(id);
ALTER TABLE ONLY public.relay_box
    ADD CONSTRAINT relay_box_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.relay_customer
    ADD CONSTRAINT relay_customer_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.relay_nonce
    ADD CONSTRAINT relay_nonce_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.relay_published
    ADD CONSTRAINT relay_published_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.relay_receipt
    ADD CONSTRAINT relay_receipt_org_id_customer_id_relay_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.relay_customer(org_id, id) ON DELETE CASCADE;
ALTER TABLE ONLY public.relay_receipt
    ADD CONSTRAINT relay_receipt_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.reorder_point
    ADD CONSTRAINT reorder_point_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.reorder_point
    ADD CONSTRAINT reorder_point_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.reorder_point
    ADD CONSTRAINT reorder_point_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.report_product
    ADD CONSTRAINT report_product_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.report_product
    ADD CONSTRAINT report_product_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.report_product
    ADD CONSTRAINT report_product_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.report_sales
    ADD CONSTRAINT report_sales_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.report_sales
    ADD CONSTRAINT report_sales_org_id_cashier_id_user_org_id_id_fk FOREIGN KEY (org_id, cashier_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.report_sales
    ADD CONSTRAINT report_sales_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.report_tender
    ADD CONSTRAINT report_tender_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.report_tender
    ADD CONSTRAINT report_tender_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.role
    ADD CONSTRAINT role_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.role_permission
    ADD CONSTRAINT role_permission_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.role_permission
    ADD CONSTRAINT role_permission_org_id_permission_id_permission_org_id_id_fk FOREIGN KEY (org_id, permission_id) REFERENCES public.permission(org_id, id);
ALTER TABLE ONLY public.role_permission
    ADD CONSTRAINT role_permission_org_id_role_id_role_org_id_id_fk FOREIGN KEY (org_id, role_id) REFERENCES public.role(org_id, id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_org_id_price_id_price_org_id_id_fk FOREIGN KEY (org_id, price_id) REFERENCES public.price(org_id, id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.sale_line
    ADD CONSTRAINT sale_line_org_id_tax_rule_id_tax_rule_org_id_id_fk FOREIGN KEY (org_id, tax_rule_id) REFERENCES public.tax_rule(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_cashier_id_user_org_id_id_fk FOREIGN KEY (org_id, cashier_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_receipt_asset_id_asset_org_id_id_fk FOREIGN KEY (org_id, receipt_asset_id) REFERENCES public.asset(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_session_id_cashier_session_org_id_id_fk FOREIGN KEY (org_id, session_id) REFERENCES public.cashier_session(org_id, id);
ALTER TABLE ONLY public.sale
    ADD CONSTRAINT sale_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_hold_id_account_hold_org_id_id_fk FOREIGN KEY (org_id, hold_id) REFERENCES public.account_hold(org_id, id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_payment_id_payment_org_id_id_fk FOREIGN KEY (org_id, payment_id) REFERENCES public.payment(org_id, id);
ALTER TABLE ONLY public.sale_tender
    ADD CONSTRAINT sale_tender_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.session_key
    ADD CONSTRAINT session_key_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.session
    ADD CONSTRAINT session_org_id_active_organization_id_fkey FOREIGN KEY (org_id, active_organization_id) REFERENCES public.org(org_id, id);
ALTER TABLE ONLY public.session
    ADD CONSTRAINT session_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.session
    ADD CONSTRAINT session_org_id_user_id_fkey FOREIGN KEY (org_id, user_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.settlement_line
    ADD CONSTRAINT settlement_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.settlement_line
    ADD CONSTRAINT settlement_line_org_id_payment_id_payment_org_id_id_fk FOREIGN KEY (org_id, payment_id) REFERENCES public.payment(org_id, id);
ALTER TABLE ONLY public.settlement_line
    ADD CONSTRAINT settlement_line_org_id_settlement_id_settlement_org_id_id_fk FOREIGN KEY (org_id, settlement_id) REFERENCES public.settlement(org_id, id);
ALTER TABLE ONLY public.settlement
    ADD CONSTRAINT settlement_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shift_movement
    ADD CONSTRAINT shift_movement_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shift_movement
    ADD CONSTRAINT shift_movement_org_id_shift_id_shift_org_id_id_fk FOREIGN KEY (org_id, shift_id) REFERENCES public.shift(org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_approver_id_user_org_id_id_fk FOREIGN KEY (org_id, approver_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_closed_by_user_org_id_id_fk FOREIGN KEY (org_id, closed_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_session_id_cashier_session_org_id_id_fk FOREIGN KEY (org_id, session_id) REFERENCES public.cashier_session(org_id, id);
ALTER TABLE ONLY public.shift
    ADD CONSTRAINT shift_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.shift_tender
    ADD CONSTRAINT shift_tender_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shift_tender
    ADD CONSTRAINT shift_tender_org_id_shift_id_shift_org_id_id_fk FOREIGN KEY (org_id, shift_id) REFERENCES public.shift(org_id, id);
ALTER TABLE ONLY public.shop_account
    ADD CONSTRAINT shop_account_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shop_address
    ADD CONSTRAINT shop_address_org_id_account_id_shop_account_org_id_id_fk FOREIGN KEY (org_id, account_id) REFERENCES public.shop_account(org_id, id) ON DELETE CASCADE;
ALTER TABLE ONLY public.shop_address
    ADD CONSTRAINT shop_address_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shop_login
    ADD CONSTRAINT shop_login_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shop_session
    ADD CONSTRAINT shop_session_org_id_account_id_shop_account_org_id_id_fk FOREIGN KEY (org_id, account_id) REFERENCES public.shop_account(org_id, id) ON DELETE CASCADE;
ALTER TABLE ONLY public.shop_session
    ADD CONSTRAINT shop_session_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.shopper_meta
    ADD CONSTRAINT shopper_meta_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_org_id_link_id_statement_link_org_id_id_fk FOREIGN KEY (org_id, link_id) REFERENCES public.statement_link(org_id, id);
ALTER TABLE ONLY public.statement_delivery
    ADD CONSTRAINT statement_delivery_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.statement_link
    ADD CONSTRAINT statement_link_org_id_created_by_user_org_id_id_fk FOREIGN KEY (org_id, created_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.statement_link
    ADD CONSTRAINT statement_link_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.statement_link
    ADD CONSTRAINT statement_link_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_alert
    ADD CONSTRAINT stock_alert_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.stock_alert
    ADD CONSTRAINT stock_alert_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_alert
    ADD CONSTRAINT stock_alert_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_org_id_actor_id_user_org_id_id_fk FOREIGN KEY (org_id, actor_id) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_org_id_device_id_device_org_id_id_fk FOREIGN KEY (org_id, device_id) REFERENCES public.device(org_id, id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_document
    ADD CONSTRAINT stock_document_org_id_supplier_id_supplier_org_id_id_fk FOREIGN KEY (org_id, supplier_id) REFERENCES public.supplier(org_id, id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_hold
    ADD CONSTRAINT stock_hold_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_document_id_stock_document_org_id_id_fk FOREIGN KEY (org_id, document_id) REFERENCES public.stock_document(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_order_id_online_order_org_id_id_fk FOREIGN KEY (org_id, order_id) REFERENCES public.online_order(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_refund_id_refund_org_id_id_fk FOREIGN KEY (org_id, refund_id) REFERENCES public.refund(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_refund_line_id_refund_line_org_id_id_fk FOREIGN KEY (org_id, refund_line_id) REFERENCES public.refund_line(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_sale_id_sale_org_id_id_fk FOREIGN KEY (org_id, sale_id) REFERENCES public.sale(org_id, id);
ALTER TABLE ONLY public.stock_movement
    ADD CONSTRAINT stock_movement_org_id_sale_line_id_sale_line_org_id_id_fk FOREIGN KEY (org_id, sale_line_id) REFERENCES public.sale_line(org_id, id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_org_id_counted_by_user_org_id_id_fk FOREIGN KEY (org_id, counted_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_org_id_product_id_product_org_id_id_fk FOREIGN KEY (org_id, product_id) REFERENCES public.product(org_id, id);
ALTER TABLE ONLY public.stock_take_line
    ADD CONSTRAINT stock_take_line_org_id_take_id_stock_take_org_id_id_fk FOREIGN KEY (org_id, take_id) REFERENCES public.stock_take(org_id, id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_org_id_branch_id_branch_org_id_id_fk FOREIGN KEY (org_id, branch_id) REFERENCES public.branch(org_id, id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_org_id_category_id_category_org_id_id_fk FOREIGN KEY (org_id, category_id) REFERENCES public.category(org_id, id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_org_id_closed_by_user_org_id_id_fk FOREIGN KEY (org_id, closed_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.stock_take
    ADD CONSTRAINT stock_take_org_id_started_by_user_org_id_id_fk FOREIGN KEY (org_id, started_by) REFERENCES public."user"(org_id, id);
ALTER TABLE ONLY public.store_change
    ADD CONSTRAINT store_change_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.store_change
    ADD CONSTRAINT store_change_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id);
ALTER TABLE ONLY public.store_day
    ADD CONSTRAINT store_day_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.store_day
    ADD CONSTRAINT store_day_org_id_store_id_store_org_id_id_fk FOREIGN KEY (org_id, store_id) REFERENCES public.store(org_id, id) ON DELETE CASCADE;
ALTER TABLE ONLY public.store
    ADD CONSTRAINT store_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.subscription
    ADD CONSTRAINT subscription_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.supplier
    ADD CONSTRAINT supplier_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.tax_class
    ADD CONSTRAINT tax_class_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.tax_rule
    ADD CONSTRAINT tax_rule_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_org_id_customer_id_customer_org_id_id_fk FOREIGN KEY (org_id, customer_id) REFERENCES public.customer(org_id, id);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_org_id_from_tier_id_loyalty_tier_org_id_id_fk FOREIGN KEY (org_id, from_tier_id) REFERENCES public.loyalty_tier(org_id, id);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.tier_notice
    ADD CONSTRAINT tier_notice_org_id_to_tier_id_loyalty_tier_org_id_id_fk FOREIGN KEY (org_id, to_tier_id) REFERENCES public.loyalty_tier(org_id, id);
ALTER TABLE ONLY public."user"
    ADD CONSTRAINT user_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.vat_return
    ADD CONSTRAINT vat_return_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.verification
    ADD CONSTRAINT verification_org_id_fkey FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.workflow_run
    ADD CONSTRAINT workflow_run_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
ALTER TABLE ONLY public.workflow_step
    ADD CONSTRAINT workflow_step_org_id_instance_id_workflow_run_org_id_instance_i FOREIGN KEY (org_id, instance_id) REFERENCES public.workflow_run(org_id, instance_id);
ALTER TABLE ONLY public.workflow_step
    ADD CONSTRAINT workflow_step_org_id_org_id_fk FOREIGN KEY (org_id) REFERENCES public.org(id);
