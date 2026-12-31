/**
 * What a Shopper Archive leaves out. Every table with an `org_id` is exported unless it is named here, so a new table
 * is in the archive by default; the coverage test fails when a name below no longer exists.
 */
export const EXCLUDED_TABLES: Record<string, string> = {
  licence_revocation: "The issuing service retains revoked machine identities across moves.",
  licence_purchase: "Payment and activation entitlements stay with the issuing service.",
  session: "Back-office sign-in sessions are live credentials.",
  verification: "One-time sign-in codes.",
  session_key:
    "The secret that signs cashier sessions. A move to the cloud carries it on its own signed channel.",
  cashier_pin:
    "PIN hashes. A move to the cloud carries them on its own signed channel, never in the file.",
  device_credential: "Register credentials. Registers relocate with a one-time code after a move.",
  device_enrollment: "One-time register enrolment codes.",
  enrollment_attempt: "Register enrolment lockout counters.",
  shop_login: "One-time shopper sign-in links.",
  shop_session: "Live shopper sessions.",
  shopper_meta: "The deployment's own bookkeeping, not the business's.",
  archive_key: "The key archives are signed with; it never leaves the database.",
  export_job: "The archives' own bookkeeping.",
  archive_import: "The cloud's record of a box moving in, with credentials in transit.",
  cloud_move: "The box's record of moving to the cloud.",
  box_move: "The cloud's record of a shop moving onto its own box, with the licence it issued.",
  relay_box:
    "The cloud's enrolment of a box with its relay org; the box is the shop, not its archive.",
  relay_nonce: "Relay request signatures kept only to refuse replays.",
  relay_published:
    "What a box last sent its relay org; a moved shop republishes from scratch when it switches Online Orders on.",
  online_availability:
    "A relay org's copy of what its box can sell online; the box republishes it from its own stock.",
};

/** Columns dropped from tables that are otherwise exported: secrets and tokens, never business data. */
export const HIDDEN_COLUMNS: Record<string, string[]> = {
  account: ["password", "access_token", "refresh_token", "id_token"],
  invitation: ["token_digest"],
  online_order: ["view_token_digest"],
  registration_request: ["verification_digest"],
  kyc_case: ["otp_digest"],
  // Sales, refunds and shifts name the session they were made in; the session moves, its token never does.
  cashier_session: ["token_hash"],
};

/** Uploaded assets. Upgraded peers also move the active, verified PDFs referenced by sales and orders. */
export const ARCHIVED_ASSET_PURPOSES = ["product_image", "kyb_document"] as const;

/** The largest blob an archive will hold in memory while it is measured. */
export const MAX_BLOB_BYTES = 64 * 1024 * 1024;

// Upgraded boxes stage archive bytes in PostgreSQL. Only registered blobs belong in a transfer.
export function isArchivedTable(name: string) {
  return name !== "archive_file" && !(name in EXCLUDED_TABLES);
}
