import { WorkflowEntrypoint, type WorkflowEvent, type WorkflowStep } from "cloudflare:workers";
import { buildInfo } from "@shopper/config";
import { runBilling } from "@shopper/core/billing";
import { createPaystack } from "@shopper/core/payments/paystack";
import { NOTIFICATION_RETRY, type Json } from "@shopper/ports";
import { hyperdriveDatabase } from "../database";
import { cloudflareQueue } from "../queue";
import { cloudflareFlow } from "./flow";

import type { BillingEnvironment } from "./types";

/** Cloudflare shell for one Shopper billing period: invoice, checkout link and dunning (instance id = org and period). */
export class BillingWorkflow extends WorkflowEntrypoint<BillingEnvironment, Json> {
  async run(event: WorkflowEvent<Json>, step: WorkflowStep) {
    await runBilling(cloudflareFlow(event, step), billingDeps(this.env), event.payload);
  }
}
export function billingDeps(env: BillingEnvironment) {
  return {
    withDatabase: hyperdriveDatabase(env.HYPERDRIVE),
    appVersion: buildInfo.version,
    queue: env.NOTIFICATIONS ? cloudflareQueue(env.NOTIFICATIONS, NOTIFICATION_RETRY) : undefined,
    paystack: env.PAYSTACK_SECRET_KEY
      ? createPaystack({ secretKey: env.PAYSTACK_SECRET_KEY, baseUrl: env.PAYSTACK_BASE_URL })
      : undefined,
  };
}
