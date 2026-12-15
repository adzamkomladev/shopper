import * as v from "valibot";

const iso = v.pipe(v.string(), v.isoTimestamp());

/** `lic/1`: the perpetual, machine-bound licence. `maintenanceUntil` only governs updates. */
export const licence = v.object({
  format: v.literal("lic/1"),
  id: v.pipe(v.string(), v.uuid()),
  org: v.pipe(v.string(), v.uuid()),
  site: v.pipe(v.string(), v.minLength(1)),
  // SHA-256 of the box's /etc/machine-id.
  machine: v.pipe(v.string(), v.regex(/^[0-9a-f]{64}$/)),
  // The box's Ed25519 public key (base64url), which signs its requests.
  key: v.string(),
  terminals: v.pipe(v.number(), v.integer(), v.minValue(1)),
  issuedAt: iso,
  maintenanceUntil: v.pipe(v.string(), v.isoDate()),
  signature: v.string(),
});
export type Licence = v.InferOutput<typeof licence>;

/** The issuer's word that this licence checked in at `confirmedAt`. */
export const confirmation = v.object({
  licence: v.pipe(v.string(), v.uuid()),
  confirmedAt: iso,
  signature: v.string(),
});
export type Confirmation = v.InferOutput<typeof confirmation>;
export const confirmationReply = v.object({
  ...confirmation.entries,
  renewed: v.optional(licence),
});

/** `reloc/1`: the cloud's word that a register now belongs at `upstream`, claimable once with `code`. */
export const relocation = v.object({
  format: v.literal("reloc/1"),
  orgId: v.pipe(v.string(), v.uuid()),
  deviceId: v.pipe(v.string(), v.uuid()),
  upstream: v.pipe(v.string(), v.url()),
  code: v.pipe(v.string(), v.minLength(16)),
  expiresAt: iso,
  signature: v.string(),
});
export type Relocation = v.InferOutput<typeof relocation>;

/** What a box's request code holds: the SHA-256 of its machine id and its own Ed25519 public key (base64url). */
export const requestCode = v.object({
  machine: v.pipe(v.string(), v.regex(/^[0-9a-f]{64}$/)),
  key: v.pipe(v.string(), v.regex(/^[A-Za-z0-9_-]{43}$/)),
});
