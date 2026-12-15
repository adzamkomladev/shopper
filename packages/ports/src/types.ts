import type { Json, RetryPolicy } from "./schemas/primitives";
import type { ratePolicies } from "./limits";

export interface Sequencer {
  // Per store, strictly increasing bigint. Gaps are allowed. floor supports archive restore.
  next(orgId: string, storeId: string, floor?: bigint): Promise<bigint>;
  assignSale(orgId: string, storeId: string, deviceId: string, localId: string): Promise<bigint>;
}
export interface CacheReader {
  get(orgId: string, key: string): Promise<Json | null>;
}
export interface CacheWriter {
  put(orgId: string, key: string, value: Json, ttlMs: number): Promise<void>;
  delete(orgId: string, key: string): Promise<void>;
}
export interface Cache {
  // Begin one scope per request. Reads after any write fail; cache is never authoritative.
  request(): CacheReader & CacheWriter;
}
export interface Blobs {
  put(orgId: string, key: string, value: Uint8Array): Promise<void>;
  get(orgId: string, key: string, maxBytes?: number): Promise<Uint8Array | null>;
  createUpload(orgId: string, key: string, options: BlobUploadOptions): Promise<BlobUpload>;
  // A short-lived GET grant straight from object storage, so a browser reads the bytes without the API.
  createDownload(orgId: string, key: string, expiresInSeconds: number): Promise<string>;
  // Shared publisher objects have no tenant prefix and never accept client uploads.
  createReleaseDownload?(key: string, expiresInSeconds: number): Promise<string>;
  delete(orgId: string, key: string): Promise<void>;
  signedUrl(orgId: string, key: string, expiresInSeconds: number): Promise<string>;
}
export type WorkflowStatus =
  | "running"
  | "waiting"
  | "completed"
  | "failed"
  | "compensating"
  | "compensated";
export interface WorkflowCheckpoint {
  instanceId: string;
  businessKey: string; // Must equal instanceId; include tenant identity for non-global keys.
  type: string;
  step: string;
  status: WorkflowStatus;
}
export interface Workflow {
  readonly instanceId: string;
  step<T extends Json>(
    name: string,
    policy: RetryPolicy,
    run: () => Promise<T>,
    compensate?: (output: T) => Promise<void>,
  ): Promise<T>;
  sleep(name: string, durationMs: number): Promise<void>;
  sleepUntil(name: string, instant: Date): Promise<void>;
  waitFor(name: string, type: string, timeoutMs: number): Promise<Json>;
  send(instanceId: string, type: string, payload: Json): Promise<void>;
  compensate(): Promise<void>;
}
// One launcher per workflow kind. Acknowledges the launch only; starting an existing id is a no-op.
export interface WorkflowLauncher {
  start(instanceId: string, params: Json): Promise<void>;
  send(instanceId: string, type: string, payload: Json): Promise<void>;
}
export interface UtcCron {
  expression: string;
  timeZone: "UTC";
}
export interface Scheduler {
  // One daily watchdog only. Business schedules use Workflow.sleepUntil.
  watchdog(schedule: UtcCron, restartDeadChains: () => Promise<void>): Promise<void>;
}
export interface Realtime {
  publish(orgId: string, storeId: string, message: Envelope): Promise<void>;
  // One socket per device; push changes with a cursor for reconnection.
  subscribe(
    orgId: string,
    storeId: string,
    deviceId: string,
    cursor: string,
    onMessage: (message: Envelope) => Promise<void>,
  ): Promise<{ close(): Promise<void> }>;
}

export interface Envelope {
  id: string;
  orgId: string;
  v: number;
  sequence: string; // Decimal bigint; consumers never rely on delivery order.
  type: string;
  payload: Json;
}
export interface Delivery {
  message: Envelope;
  attempts: number;
  ack(): Promise<void>; // Explicit acknowledgement, never on handler return.
  retry(): Promise<void>; // Apply policy; exhausted messages go to the dead-letter path.
}
export interface Queue {
  readonly policy: RetryPolicy;
  send(message: Envelope): Promise<void>;
}
// Cloudflare pushes batches to the consumer, so delivery is a handler, not a pull.
export type QueueHandler = (delivery: Delivery) => Promise<void>;

export type BlobUploadOptions = { contentType: string; expiresInSeconds: number };
export type BlobUpload = {
  url: string;
  method: "PUT";
  headers: Record<string, string>;
  expiresAt: number;
};

export type CacheRecord = { orgId: string; key: string; value: Json; expiresAt: number };

export type RenderFormat = "pdf" | "png";
export interface Renderer {
  // Renders a stored receipt JSON; PNG is paper dots wide, PDF is one page at paper width.
  receipt(
    receipt: Json,
    options: { paperMm: 58 | 80; reprint: boolean },
    format: RenderFormat,
  ): Promise<Uint8Array>;
  // Renders a customer statement document as a PDF: one A4-wide page, as tall as the entries need.
  statement(statement: Json): Promise<Uint8Array>;
}

/** One VAT invoice or credit note for the GRA SDC; the invoice number makes a resubmission idempotent. */
export type SdcSubmission = { invoiceNumber: string; payload: Json };
export type SdcResult =
  | {
      status: "accepted";
      sdcId: string;
      counter: number;
      signature: string;
      qr: string;
      signedAt: string;
    }
  | { status: "rejected"; code: string; message: string };
export interface Sdc {
  // A rejection is final. An unreachable SDC or a server error throws SdcUnavailable, which the lane retries.
  submit(submission: SdcSubmission): Promise<SdcResult>;
}
export interface Lane {
  // One ordered lane per store. Enqueueing a document twice submits it once.
  enqueue(orgId: string, storeId: string, docId: string): Promise<void>;
}
export interface StockHolds {
  // Arms one branch's release of expired online-order holds at `expiresAt`; the earliest armed time wins. PostgreSQL
  // keeps the holds, and availability already ignores an expired one, so a late release never oversells.
  watch(orgId: string, branchId: string, expiresAt: Date): Promise<void>;
}
export type RatePolicy = keyof typeof ratePolicies;
export interface RateLimiter {
  // True while `key` is within its policy's budget for the current window; false once it is spent.
  limit(policy: RatePolicy, key: string): Promise<boolean>;
}
