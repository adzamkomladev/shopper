import { Hono } from "hono";
import { releaseDownloads } from "@shopper/assets";
import { and, eq } from "drizzle-orm";
import { licencePurchase } from "@shopper/db-pg";
import {
  BOX_LICENCE,
  BOX_PREPAY,
  BOX_REGISTER,
  BOX_SUPPORT_RENEWAL,
  boxQuote,
  boxOptions,
} from "@shopper/core/billing";
import { buildInfo } from "@shopper/config";
import * as v from "valibot";
import { uuidV7Schema } from "@shopper/ports";
import {
  activation,
  issuePurchasedLicence,
  PaymentRequired,
  moveLicence,
} from "@shopper/core/billing";
import { isReadOnly, readBilling, openLicencePurchase } from "@shopper/core/billing";
import { commandContext } from "./stock/context";
import { isRelayOrg } from "@shopper/core/relay";
import { leavingMove } from "@shopper/export";
import { activeCloudMove } from "../middleware/moved";
import { problem } from "../middleware/problem";
import { requirePermission } from "../middleware/require/permission";
import type { ShopperDatabase } from "@shopper/db-pg";
import type { ApiEnvironment, ApiOptions } from "../types";

/**
 * The org's Shopper subscription and invoices with their checkout links, and on the box its licence (billing.manage);
 * open while read-only.
 */
export function billingRoutes(options: ApiOptions) {
  const app = new Hono<ApiEnvironment>();
  const database = options.database!;
  if (options.licenceSigningKey) {
    const manage = requirePermission(options.authentication, "billing.manage");
    const purchase = async (orgId: string) =>
      (
        await database
          .select()
          .from(licencePurchase)
          .where(and(eq(licencePurchase.orgId, orgId), eq(licencePurchase.kind, "licence")))
      )[0];
    app.get("/billing/licence", manage, async (c) => {
      const orgId = c.get("principal").orgId;
      if (!(await isRelayOrg(database, orgId)))
        return c.json({ error: "Only Box accounts can buy a licence." }, 409);
      const choices = v.parse(boxOptions, {
        extraTerminals: Number(c.req.query("extraTerminals") ?? 0),
        years: Number(c.req.query("years") ?? 1),
      });
      return c.json({
        ...boxQuote(choices.extraTerminals, choices.years),
        prices: {
          site: BOX_LICENCE,
          seat: BOX_REGISTER,
          annual: BOX_SUPPORT_RENEWAL,
          prepay: BOX_PREPAY,
        },
        purchase: (await purchase(orgId)) ?? null,
      });
    });
    app.get("/billing/downloads", manage, async (c) => {
      c.header("Cache-Control", "private, no-store");
      return c.json({
        ...(await releaseDownloads(database, commandContext(c.get("principal")), options.blobs)),
        till: buildInfo.tillDownloadUrl || `${buildInfo.boxDownloadBase}/Shopper-Setup-x64.exe`,
      });
    });
    const issuer = options.licenceSigningKey;
    app.post("/billing/licence/:id/moves", manage, async (c) => {
      const id = v.parse(uuidV7Schema, c.req.param("id"));
      const body = v.parse(activation, await c.req.json().catch(() => null));
      const moved = await moveLicence(database, commandContext(c.get("principal")), {
        ...body,
        id,
        issuer,
      });
      return c.json(moved.licence);
    });
    app.post(
      "/billing/licence/purchases/:id/licence",
      requirePermission(options.authentication, "billing.manage"),
      async (c) => {
        const id = v.parse(uuidV7Schema, c.req.param("id"));
        const body = v.parse(activation, await c.req.json().catch(() => null));
        return c.json(
          await issuePurchasedLicence(database, commandContext(c.get("principal")), {
            ...body,
            id,
            issuer,
            now: new Date(),
          }),
        );
      },
    );
    app.post(
      "/billing/licence/purchases",
      requirePermission(options.authentication, "billing.manage"),
      async (c) => {
        const principal = c.get("principal");
        if (!(await isRelayOrg(database, principal.orgId)))
          return c.json({ error: "Only Box accounts can buy a licence." }, 409);
        if (!options.paystack || !options.baseURL)
          return c.json({ error: "Checkout is unavailable." }, 503);
        return c.json(
          await openLicencePurchase(database, commandContext(principal), {
            ...v.parse(boxOptions, await c.req.json().catch(() => null)),
            initialize: options.paystack.initialize,
            baseURL: options.baseURL,
          }),
        );
      },
    );
  }
  // Any member: the shell shows its read-only banner from this.
  app.get("/billing/status", async (c) => {
    const principal = await options.authentication?.resolvePrincipal(c.req.raw);
    if (!principal) return c.json({ error: "Authentication required" }, 401);
    const licence = await options.licence?.status();
    return c.json({
      readOnly: await isReadOnly(database, principal.orgId),
      // The box's licence state for the banner; the cloud has none.
      licence: licence
        ? { state: licence.state, reason: licence.reason, locksAt: licence.locksAt }
        : null,
      // A box moving (or moved) to the cloud only reads: the banner says so to every member.
      move: options.cloudMoves ? await movingTo(database) : null,
      // A cloud shop moving onto its own box only reads here, and for good once it has moved.
      onPrem: options.licenceSigningKey
        ? ((await leavingMove(database, principal.orgId))?.status ?? null)
        : null,
      // A relay org (v1.5) is its box's projection: the cloud back office only reads.
      relay: await isRelayOrg(database, principal.orgId),
    });
  });
  app.use("/billing", requirePermission(options.authentication, "billing.manage"));
  app.get("/billing", async (c) =>
    c.json({
      ...(await readBilling(database, c.get("principal").orgId)),
      licence: (await options.licence?.status()) ?? null,
    }),
  );
  app.onError((error, c) =>
    error instanceof PaymentRequired ? c.json({ error: error.message }, 402) : problem(error, c),
  );
  return app;
}

async function movingTo(database: ShopperDatabase) {
  const move = await activeCloudMove(database);
  return move ? { status: move.status, cloudUrl: move.cloudUrl } : null;
}
