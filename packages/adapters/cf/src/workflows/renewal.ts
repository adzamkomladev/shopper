import { WorkflowEntrypoint, type WorkflowEvent, type WorkflowStep } from "cloudflare:workers";
import type { Json } from "@shopper/ports";
import { runRenewal } from "@shopper/core/billing";
import { cloudflareFlow } from "./flow";
import { billingDeps } from "./billing";
import type { BillingEnvironment } from "./types";
export class RenewalWorkflow extends WorkflowEntrypoint<BillingEnvironment, Json> {
  async run(event: WorkflowEvent<Json>, step: WorkflowStep) {
    await runRenewal(cloudflareFlow(event, step), billingDeps(this.env), event.payload);
  }
}
