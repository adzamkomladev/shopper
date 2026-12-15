import { runRenewal, renewalParams, type BillingDeps } from "@shopper/core/billing";
import type { Launch } from "../types";
import { memoryLaunch } from "./launch";

export function boxRenewalFlows(deps: BillingDeps, launch: Launch = memoryLaunch) {
  return launch("renewal", renewalParams, (flow, params) => runRenewal(flow, deps, params));
}
