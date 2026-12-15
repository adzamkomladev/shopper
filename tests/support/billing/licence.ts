import { afterAll, beforeAll, expect } from "vite-plus/test";
import { boxCache, boxRateLimiter } from "@shopper/adapters-box";
import { serveRuntime } from "@shopper/api/runtime";
import { generateKey } from "@shopper/core/licence";
import { createPaystack } from "@shopper/core/payments/paystack";
import { startPaystackFake } from "../../../tooling/paystack/server";
import { sessionCookie } from "../portal/runtime";
import { db, signup, secret } from "../onboarding/world";

const cache = boxCache(":memory:");
let paystack: Awaited<ReturnType<typeof startPaystackFake>>;
export let issuer: Awaited<ReturnType<typeof generateKey>>;
beforeAll(async () => {
  paystack = await startPaystackFake();
  issuer = await generateKey();
});
afterAll(async () => {
  cache.close();
  await paystack.stop();
});

export async function buyer(offer = "box") {
  const shop = await signup(offer);
  await shop.verify();
  await shop.complete();
  const options = {
    database: db,
    cache: cache.cache,
    rateLimiter: boxRateLimiter(),
    clientIP: "192.0.2.3",
    secret,
    baseURL: "http://localhost",
    licenceSigningKey: issuer.privateKey,
    paystack: createPaystack(paystack),
    paystackSecret: paystack.secretKey,
  };
  const request = (path: string, body?: unknown, cookie = "") =>
    serveRuntime(
      new Request(options.baseURL + path, {
        method: body ? "POST" : "GET",
        headers: {
          "X-Shopper-Org": shop.id,
          "content-type": "application/json",
          origin: options.baseURL,
          cookie,
        },
        body: JSON.stringify(body),
      }),
      options,
    );
  const response = await request("/api/auth/sign-in/email", {
    email: shop.email,
    password: "onboarding-password-123",
  });
  expect(response.status, await response.clone().text()).toBe(200);
  const cookie = sessionCookie(response);
  const call = (path: string, body?: unknown) => request(path, body, cookie);
  return { orgId: shop.id, call, open: () => call("/billing/licence/purchases", {}), options };
}
