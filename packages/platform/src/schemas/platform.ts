import * as v from "valibot";
import { QUEUE_TABS } from "../lib/kyb/status";

export const kybStatuses = [
  "draft",
  "submitted",
  "checks_failed",
  "in_review",
  "approved",
  "rejected",
  "expired",
] as const;
const status = v.picklist(kybStatuses);
const day = v.nullable(v.string());
// A short-lived link to a scan; the decision's answer and a host without object storage carry none.
const scan = v.optional(v.nullable(v.string()), null);

export const platformOrg = v.object({
  id: v.string(),
  name: v.string(),
  slug: v.nullable(v.string()),
});

export const queueItem = v.object({
  orgId: v.string(),
  shop: v.string(),
  businessName: v.nullable(v.string()),
  status,
  version: v.number(),
  submittedAt: day,
  expiresOn: day,
  payouts: v.boolean(),
});
export const queue = v.array(queueItem);

const check = v.object({ check: v.string(), ok: v.boolean(), reason: v.optional(v.string()) });
export const kybCase = v.object({
  orgId: v.string(),
  shop: v.string(),
  code: v.nullable(v.string()),
  status,
  version: v.number(),
  businessName: v.nullable(v.string()),
  registrationNumber: v.nullable(v.string()),
  tin: v.nullable(v.string()),
  settlementBank: v.nullable(v.string()),
  settlementAccount: v.nullable(v.string()),
  directors: v.array(
    v.object({
      name: v.string(),
      ghanaCard: v.string(),
      cardExpiresOn: v.string(),
      link: scan,
    }),
  ),
  documents: v.array(v.object({ kind: v.string(), expiresOn: v.nullable(v.string()), link: scan })),
  checks: v.array(check),
  submittedAt: day,
  decidedAt: day,
  decisionNote: v.nullable(v.string()),
  expiresOn: day,
  payouts: v.boolean(),
});

export const tenants = v.array(
  v.object({
    id: v.string(),
    name: v.string(),
    code: v.nullable(v.string()),
    createdAt: v.string(),
    onboarding: v.nullable(v.picklist(["setup", "trading"])),
    firstSaleAt: day,
    kybStatus: v.nullable(status),
    payouts: v.boolean(),
    updateChannel: v.picklist(["pilot", "stable"]),
  }),
);
export const tenantChannel = v.object({
  id: v.string(),
  updateChannel: v.picklist(["pilot", "stable"]),
});

/** The queue's tab, kept in the address. */
export const queueSearch = v.object({
  status: v.optional(v.picklist(QUEUE_TABS), "in_review"),
});

/** An approval's note is optional; a rejection tells the shop what to fix. */
export const approvalNote = v.object({ note: v.string() });
export const decisionNote = v.object({
  note: v.pipe(v.string(), v.trim(), v.minLength(1, "Say what the shop must fix")),
});

/** Every enrolled on-prem box's health, as `/platform/relays` lists it (v1.5 Day 53). */
export const relays = v.array(
  v.object({
    licenceId: v.string(),
    orgId: v.string(),
    site: v.string(),
    onlineOrders: v.boolean(),
    revokedAt: v.nullable(v.string()),
    maintenanceUntil: v.nullable(v.string()),
    lastSeenAt: v.nullable(v.string()),
    publishLagMs: v.nullable(v.number()),
    lastPublishedAt: v.nullable(v.string()),
    waiting: v.number(),
    oldestWaitingAt: v.nullable(v.string()),
    billing: v.nullable(v.picklist(["active", "past_due", "read_only"])),
  }),
);

/** One enrolled box as its add-on switch answers. */
export const relayBox = v.object({ licenceId: v.string(), onlineOrders: v.boolean() });
