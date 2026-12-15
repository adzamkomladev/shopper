import { env, introspectWorkflowInstance } from "cloudflare:test";
import { test, expect } from "vite-plus/test";
import { v7 } from "uuid";
import { eq } from "drizzle-orm";
import { cloudflareDatabase, cloudflareLauncher } from "@shopper/adapters-cf";
import { defineCommand } from "@shopper/audit";
import { org, workflowRun } from "@shopper/db-pg";
import { renewalId } from "@shopper/core/billing";

const bindings = env as { HYPERDRIVE: Hyperdrive; RENEWAL: Workflow };
const seed = defineCommand({
  name: "test.renewal",
  async run(tx, ctx) {
    await tx.insert(org).values({ id: ctx.orgId, name: "Relay", mode: "relay" });
    return {};
  },
  audit: () => ({}),
});
test("workerd closes a superseded licence renewal without attempting payment", async () => {
  const connection = await cloudflareDatabase(bindings.HYPERDRIVE.connectionString);
  try {
    const orgId = v7();
    await seed(connection.db, { orgId, appVersion: "test" }, {});
    const licenceId = v7(),
      maintenanceUntil = "2020-01-01";
    const id = renewalId(licenceId, maintenanceUntil);
    await using instance = await introspectWorkflowInstance(bindings.RENEWAL, id);
    await cloudflareLauncher(bindings.RENEWAL).start(id, { orgId, licenceId, maintenanceUntil });
    await instance.waitForStatus("complete");
    expect(
      await connection.db.select().from(workflowRun).where(eq(workflowRun.instanceId, id)),
    ).toMatchObject([{ type: "renewal", status: "completed" }]);
  } finally {
    await connection.close();
  }
}, 60000);
