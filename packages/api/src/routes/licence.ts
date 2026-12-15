import { Hono } from "hono";
import { installRenewal, licenceMoved } from "@shopper/core/billing";
import { commandContext } from "./stock/context";
import { problem } from "../middleware/problem";
import { and, eq } from "drizzle-orm";
import { licencePurchase as p } from "@shopper/db-pg";
import { licence as signedLicence } from "@shopper/core/licence";
import * as v from "valibot";
import { confirmLicence, publicKeyOf, verifySignedRequest } from "@shopper/core/licence";
import { requirePermission } from "../middleware/require/permission";
import type { ApiEnvironment, ApiOptions } from "../types";

/**
 * The cloud confirms a box's licence-signed check-in (public on purpose: the signature is the credential); the box
 * checks in on an owner's request. The box shows its licence on the billing routes.
 */
export function licenceRoutes(options: ApiOptions) {
  const app = new Hono<ApiEnvironment>();
  const signingKey = options.licenceSigningKey;
  if (signingKey)
    app.post("/licence/confirmations", async (c) => {
      const now = new Date();
      const licence = await verifySignedRequest(c.req.raw, {
        issuer: publicKeyOf(signingKey),
        now,
      });
      if (!licence) return c.json({ error: "Not a genuine licence check-in" }, 401);
      if (options.database) {
        if (await licenceMoved(options.database, licence.org, licence.id))
          return c.json({ error: "This licence was moved to another box." }, 410);
        const [row] = await options.database
          .select({ value: p.licence })
          .from(p)
          .where(
            and(
              eq(p.orgId, licence.org),
              eq(p.licenceId, licence.id),
              eq(p.machine, licence.machine),
            ),
          );
        const updated = row && v.parse(signedLicence, row.value);
        if (
          updated &&
          updated.key === licence.key &&
          updated.maintenanceUntil > licence.maintenanceUntil
        )
          return c.json({
            ...(await confirmLicence(signingKey, licence.id, now)),
            renewed: updated,
          });
      }
      return c.json(await confirmLicence(signingKey, licence.id, now));
    });
  const box = options.licence;
  if (!box) return app;
  app.onError(problem);
  app.post(
    "/licence/renewals",
    requirePermission(options.authentication, "billing.manage"),
    async (c) => {
      if (!box.renew || !options.database) return c.json({ error: "Renewal unavailable" }, 503);
      await installRenewal(options.database, commandContext(c.get("principal")), {
        renew: box.renew.bind(box),
        value: await c.req.json().catch(() => null),
      });
      return c.json(await box.status());
    },
  );
  app.post(
    "/licence/checks",
    requirePermission(options.authentication, "billing.manage"),
    async (c) => c.json(await box.checkIn()),
  );
  return app;
}
