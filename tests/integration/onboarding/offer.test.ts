import { afterAll, expect, test } from "vite-plus/test";
import { eq } from "drizzle-orm";
import { serveRuntime } from "@shopper/api/runtime";
import { boxCache, boxRateLimiter } from "@shopper/adapters-box";
import { createLinkToken } from "@shopper/auth";
import { org, subscription } from "@shopper/db-pg";
import { db, authFlows, secret, service } from "../../support/onboarding/world";

const cache = boxCache(":memory:");
afterAll(() => cache.close());
test.each(["cloud", "box", undefined, "invalid"])("signup offer %s", async (offer) => {
  const name = offer ?? "default";
  const response = await serveRuntime(
    new Request("http://localhost/onboarding/start", {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({
        name: "Ama",
        shopName: name,
        shopCode: name,
        email: `${name}@example.com`,
        offer,
      }),
    }),
    {
      database: db,
      cache: cache.cache,
      secret,
      linkSecret: secret,
      authFlows,
      baseURL: "http://localhost",
      publicOnboarding: true,
      rateLimiter: boxRateLimiter(),
      clientIP: "192.0.2.1",
    },
  );
  if (offer === "invalid") return expect(response.status).toBe(400);
  expect(response.status).toBe(201);
  const { id } = await response.json();
  const token = await createLinkToken(secret, "registration", id);
  await service().verify({ id, token });
  await service().complete({ id, token, password: "registration-password-123" });
  expect(await db.select({ mode: org.mode }).from(org).where(eq(org.id, id))).toEqual([
    { mode: offer === "box" ? "relay" : "full" },
  ]);
  expect(await db.select().from(subscription).where(eq(subscription.orgId, id))).toHaveLength(
    offer === "box" ? 0 : 1,
  );
});
