import { afterAll, beforeAll, expect } from "vite-plus/test";
import { boxCache, boxRateLimiter } from "@shopper/adapters-box";
import { serveRuntime } from "@shopper/api/runtime";
import { generateKey } from "@shopper/core/licence";
import { createPaystack } from "@shopper/core/payments/paystack";
import { startPaystackFake, signWebhook } from "../../../tooling/paystack/server";
import { toPesewas, type Money } from "@shopper/money";
import { sessionCookie } from "../portal/runtime";
import { db, signup, secret } from "../onboarding/world";

const cache = boxCache(":memory:");
export const code = (machine: string, key: string) =>
  Buffer.from(JSON.stringify({ machine, key })).toString("base64url");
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
  const pay = (reference: string, amount: Money) => {
    const body = JSON.stringify({
      event: "charge.success",
      data: { reference, status: "success", amount: toPesewas(amount) },
    });
    return serveRuntime(
      new Request(options.baseURL + "/webhooks/paystack", {
        method: "POST",
        headers: {
          "content-type": "application/json",
          "x-paystack-signature": signWebhook(paystack.secretKey, body),
        },
        body,
      }),
      options,
    );
  };
  return { orgId: shop.id, call, open: () => call("/billing/licence/purchases", {}), options, pay };
}
