import { eq, sql } from "drizzle-orm";
import { defineCommand } from "@shopper/audit";
import { org, relayBox, subscription, type ShopperTransaction } from "@shopper/db-pg";
import type { Licence } from "../licence";
import { ManagementError } from "../management";
import { provisionOrg } from "../provisioning";
import { licenceMoved } from "../billing/licence/move";

/**
 * Shopper staff enrol an on-prem box with its relay org: the org named by its licence, created in relay mode on first
 * enrolment. A shop that already trades in the cloud never becomes a relay. Enrolling again sets the add-on flag and
 * leaves a revocation in place. The platform org's chain records it.
 */
export const enrolRelay = defineCommand({
  name: "platform.relay.enrol",
  async run(
    tx,
    context,
    input: {
      licence: Licence;
      onlineOrders: boolean;
      metadata: { schemaVersion: number; syncProtocol: number; archiveFormat: number };
    },
  ) {
    const licence = input.licence;
    if (await licenceMoved(tx, licence.org, licence.id))
      throw new ManagementError("This licence was moved to another box.", 409);
    if (input.onlineOrders) refuseLapsed(licence.maintenanceUntil);
    const [existing] = await tx
      .select({ mode: org.mode })
      .from(org)
      .where(eq(org.id, licence.org))
      .for("update");
    if (existing && existing.mode !== "relay")
      throw new ManagementError(
        "This shop already runs in the cloud, so it cannot be a relay.",
        409,
      );
    if (!existing)
      await provisionOrg(
        tx,
        { orgId: licence.org, appVersion: context.appVersion },
        { name: licence.site, mode: "relay", metadata: input.metadata },
      );
    const [row] = await tx
      .insert(relayBox)
      .values({
        orgId: licence.org,
        licenceId: licence.id,
        machine: licence.machine,
        onlineOrders: input.onlineOrders,
        site: licence.site,
        maintenanceUntil: licence.maintenanceUntil,
      })
      .onConflictDoUpdate({
        target: relayBox.licenceId,
        set: {
          onlineOrders: input.onlineOrders,
          site: licence.site,
          maintenanceUntil: licence.maintenanceUntil,
          updatedAt: sql`now()`,
        },
      })
      .returning();
    if (row!.onlineOrders) await subscribe(tx, row!.orgId);
    return row!;
  },
  audit: (_input, row) => ({
    orgId: row.orgId,
    licenceId: row.licenceId,
    machine: row.machine,
    onlineOrders: row.onlineOrders,
  }),
});

/**
 * Switches the Online Orders add-on for an enrolled box. On needs support current (Day 53) and starts the relay org's
 * monthly add-on billing the first time; off always works.
 */
export const setRelayOnlineOrders = defineCommand({
  name: "platform.relay.online_orders",
  async run(tx, _context, input: { licenceId: string; onlineOrders: boolean }) {
    const [enrolled] = await tx
      .select({ maintenanceUntil: relayBox.maintenanceUntil })
      .from(relayBox)
      .where(eq(relayBox.licenceId, input.licenceId));
    if (!enrolled) throw new ManagementError("No box is enrolled with that licence", 404);
    if (input.onlineOrders) refuseLapsed(enrolled.maintenanceUntil);
    const [row] = await tx
      .update(relayBox)
      .set({ onlineOrders: input.onlineOrders, updatedAt: sql`now()` })
      .where(eq(relayBox.licenceId, input.licenceId))
      .returning();
    if (row!.onlineOrders) await subscribe(tx, row!.orgId);
    return row!;
  },
  audit: (_input, row) => ({
    orgId: row.orgId,
    licenceId: row.licenceId,
    onlineOrders: row.onlineOrders,
  }),
});

/** Revokes a licence for the relay for good (a stolen or replaced box); revoking again keeps the first time. */
export const revokeRelay = defineCommand({
  name: "platform.relay.revoke",
  async run(tx, _context, input: { licenceId: string }) {
    const [row] = await tx
      .update(relayBox)
      .set({ revokedAt: sql`coalesce(${relayBox.revokedAt}, now())`, updatedAt: sql`now()` })
      .where(eq(relayBox.licenceId, input.licenceId))
      .returning();
    if (!row) throw new ManagementError("No box is enrolled with that licence", 404);
    return row;
  },
  audit: (_input, row) => ({
    orgId: row.orgId,
    licenceId: row.licenceId,
    revokedAt: row.revokedAt!.toISOString(),
  }),
});

/** Online Orders needs support current (it runs to the end of its Accra day); a box enrolled before Day 53 has none on record. */
function refuseLapsed(maintenanceUntil: string | null) {
  if (maintenanceUntil && maintenanceUntil < new Date().toISOString().slice(0, 10))
    throw new ManagementError(
      "Support for this licence has ended. Renew it before switching Online Orders on.",
      409,
    );
}

/** The relay org's add-on subscription, once: billed monthly from a month on, as a cloud shop from signup. */
async function subscribe(tx: ShopperTransaction, orgId: string) {
  await tx
    .insert(subscription)
    .values({
      orgId,
      billingDay: Math.min(new Date().getUTCDate(), 28),
      nextInvoiceOn: sql`(current_date + interval '1 month')::date`,
    })
    .onConflictDoNothing({ target: subscription.orgId });
}
