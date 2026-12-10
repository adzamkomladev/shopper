// v1.5 Day 53: "What leaves your building". The box portal lists exactly what the box sends Shopper's cloud. The list
// is checked against the relay's own allowlist (its strict schemas): a field the box may send that the owner is not
// shown fails here, and so does a field shown that nothing sends. The purge period is the owner's to set.
import { afterAll, beforeAll, expect, test } from "vite-plus/test";
import { and, eq } from "drizzle-orm";
import { v7 } from "uuid";
import * as schema from "@shopper/db-pg";
import { relayImageOffer } from "@shopper/assets/schemas";
import { createApi, type ApiAuthentication } from "@shopper/api";
import {
  NEVER_PUBLISHED,
  RESIDENCY,
  relayBatch,
  relayCustomers,
  relayHeartbeatBody,
  relayOrderEvents,
} from "@shopper/core/relay";
import { shopWorld } from "../../support/shop/world";

let world: Awaited<ReturnType<typeof shopWorld>>;
beforeAll(async () => {
  world = await shopWorld();
}, 120_000);
afterAll(async () => world?.close());

type Node = { entries?: Record<string, Node>; item?: Node; wrapped?: Node; options?: Node[] };
/** Every field name in a schema with the names above it. A receipt is the printed receipt itself: not walked. */
const fields = (node: Node, above: string[] = []): string[][] => [
  ...Object.entries(node.entries ?? {}).flatMap(([key, inner]) => [
    [...above, key],
    ...(key === "receipt" ? [] : fields(inner, [...above, key])),
  ]),
  ...[node.item, node.wrapped, ...(node.options ?? [])]
    .filter((inner): inner is Node => !!inner)
    .flatMap((inner) => fields(inner, above)),
];
// What ties rows together or holds them: not data about the shop.
const STRUCTURE = new Set([
  "id",
  "productId",
  "shop",
  "stores",
  "branches",
  "fulfilment",
  "categories",
  "products",
  "prices",
  "availability",
  "customers",
  "withdrawn",
  "events",
]);

test("every field the box can send is on the page, and nothing on the page is not sent", () => {
  const shown = new Set(RESIDENCY.flatMap((group) => group.fields.map(([key]) => key as string)));
  const sent = [relayBatch, relayCustomers, relayOrderEvents, relayImageOffer, relayHeartbeatBody]
    .flatMap((body) => fields(body as Node))
    .filter((path) => !STRUCTURE.has(path.at(-1)!));
  // A field is shown by its own name or the name of what holds it (a tax rule's rates, a customer's points).
  const hidden = sent.filter((path) => !path.some((key) => shown.has(key)));
  expect(hidden.map((path) => path.join("."))).toEqual([]);
  const names = new Set(sent.flat());
  expect([...shown].filter((key) => !names.has(key))).toEqual([]);
  // Every group says something, in words an owner reads.
  for (const group of RESIDENCY)
    for (const [, label] of group.fields) expect(label).toMatch(/^[A-Z][^_]+$/);
  expect(NEVER_PUBLISHED.join(" ")).toMatch(/Cost prices.*suppliers.*Staff.*audit log/s);
});

test("on a box the page lists what leaves and the purge period, which the owner sets", async () => {
  const [owner] = await world.db
    .insert(schema.user)
    .values({ orgId: world.a.orgId, email: "owner@residency.test", name: "Ama Owner" })
    .returning();
  const owners = { orgId: world.a.orgId, userId: owner!.id, roleId: v7(), roleName: "owner" };
  const authentication: ApiAuthentication = {
    resolvePrincipal: async () => owners,
    hasPermission: async () => true,
  };
  const publisher = { start: async () => undefined, send: async () => undefined };
  const box = createApi({ database: world.db, authentication, relayPublisher: publisher });
  const cloud = createApi({ database: world.db, authentication });
  const call = (api: typeof box, method: string, body?: unknown) =>
    api.fetch(
      new Request("https://box.test/settings/online", {
        method,
        headers: { "content-type": "application/json" },
        body: body === undefined ? undefined : JSON.stringify(body),
      }),
    );

  const read = await (await call(box, "GET")).json();
  expect(read).toMatchObject({ box: true, purgeDays: 30 });
  expect(read.residency).toEqual({ published: RESIDENCY, never: NEVER_PUBLISHED });
  // The cloud is not where the data leaves from: it has no such list.
  expect((await (await call(cloud, "GET")).json()).residency).toBeUndefined();

  for (const purgeDays of [0, 366, 1.5, "30"])
    expect((await call(box, "PUT", { onlineOrders: false, purgeDays })).status).toBe(400);
  const saved = await call(box, "PUT", { onlineOrders: false, purgeDays: 14 });
  expect(saved.status).toBe(200);
  expect(await saved.json()).toMatchObject({ purgeDays: 14 });
  const [audit] = await world.db
    .select({ payload: schema.auditLog.payload })
    .from(schema.auditLog)
    .where(
      and(eq(schema.auditLog.orgId, world.a.orgId), eq(schema.auditLog.command, "settings.online")),
    );
  expect(audit?.payload).toEqual({ onlineOrders: false, buffer: 0, purgeDays: 14 });
});
