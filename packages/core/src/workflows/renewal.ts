import * as v from "valibot";
import { WorkflowTimeoutError, type Workflow } from "@shopper/ports";
import { renewalParams } from "../billing/schemas/base";
import { renewalId, recordRenewal, remindRenewal } from "../billing/licence/renew";
import type { BillingDeps } from "../billing/types";

const policy = { maxAttempts: 5, delayMs: 1000, backoff: "exponential" } as const;
const DAY = 86400000;
export async function runRenewal(
  flow: Pick<Workflow, "instanceId" | "step" | "sleepUntil" | "waitFor">,
  deps: BillingDeps,
  raw: unknown,
) {
  const params = v.parse(renewalParams, raw);
  const id = renewalId(params.licenceId, params.maintenanceUntil);
  if (flow.instanceId !== id)
    throw new Error("Renewal requires the licensed term as its business key");
  const ctx = { orgId: params.orgId, appVersion: deps.appVersion, queue: deps.queue };
  const checkpoint = (step: string, done = false) => ({
    instanceId: id,
    businessKey: id,
    type: "renewal",
    step,
    status: done ? ("completed" as const) : ("waiting" as const),
  });
  const record = (step: string) =>
    flow.step(step, policy, () =>
      deps.withDatabase((db) =>
        recordRenewal(
          db,
          ctx,
          { licenceId: params.licenceId, step },
          checkpoint(step, step !== "scheduled"),
        ),
      ),
    );
  await record("scheduled");
  const due = Date.parse(params.maintenanceUntil);
  await flow.sleepUntil("first", new Date(due - 30 * DAY));
  for (const days of [30, 7, 0]) {
    const step = `remind-${days}`;
    const result = await flow.step(step, policy, () =>
      deps.withDatabase((db) =>
        remindRenewal(
          db,
          ctx,
          { ...params, days, initialize: deps.paystack?.initialize },
          checkpoint(step, days === 0),
        ),
      ),
    );
    if (!days) return;
    if (!result.active) {
      await record("closed");
      return;
    }
    const deadline = due - (days === 30 ? 7 : 0) * DAY;
    try {
      await flow.waitFor(`payment-${days}`, "renewal.paid", Math.max(1, deadline - Date.now()));
    } catch (error) {
      if (error instanceof WorkflowTimeoutError) continue;
      throw error;
    }
    await record("paid");
    return;
  }
}
