import * as v from "valibot";
import { orgSummary } from "@shopper/core/schemas";

export const session = v.nullable(
  v.object({ user: v.object({ id: v.string(), name: v.string(), email: v.string() }) }),
);
export const done = v.object({ success: v.boolean() });
export const optionalOrg = v.nullable(orgSummary);
