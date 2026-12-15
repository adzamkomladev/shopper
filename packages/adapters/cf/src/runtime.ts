import { createPaystack } from "@shopper/core/payments/paystack";
import { isPublicRequest, publicApi, runtimeUnavailable, serveRuntime } from "@shopper/api/runtime";
import { cloudflareBlobs, cloudflareCache } from "./storage";
import { cloudflareResponse } from "./response";
import { cloudflareLive } from "./live";
import { cloudflareRealtime } from "./realtime";
import { cloudflareQueue } from "./queue";
import { cloudflareRenderer } from "./renderer";
import { NOTIFICATION_RETRY } from "@shopper/ports";
import { cloudflareDatabase } from "./database";
import { cloudflareLauncher } from "./launcher";
import { cloudflareSequencer } from "./sequencer";
import { cloudflareLane } from "./lane";
import { cloudflareStockHolds } from "./holds";
import { cloudflareHubtel } from "./hubtel";
import { cloudflareRateLimiter } from "./ratelimit";
import { cloudflareTurnstile } from "./turnstile";
import type { CloudflareRuntimeEnvironment } from "./runtime/types";

const s3 = (env: CloudflareRuntimeEnvironment, bucket?: string) =>
  env.SHOPPER_S3_ENDPOINT && bucket
    ? {
        endpoint: env.SHOPPER_S3_ENDPOINT,
        bucket,
        accessKeyId: env.SHOPPER_S3_ACCESS_KEY_ID ?? "",
        secretAccessKey: env.SHOPPER_S3_SECRET_ACCESS_KEY ?? "",
        region: env.SHOPPER_S3_REGION ?? "",
      }
    : undefined;

export async function cloudflareRuntime(
  request: Request,
  env: CloudflareRuntimeEnvironment,
): Promise<Response> {
  if (isPublicRequest(request)) return publicApi.fetch(request);
  if (!env.SHOPPER_AUTH_SECRET || !env.SHOPPER_AUTH_URL || !env.HYPERDRIVE)
    return runtimeUnavailable();
  const connection = await cloudflareDatabase(env.HYPERDRIVE.connectionString);
  const response = await serveRuntime(request, {
    database: connection.db,
    sequencer: cloudflareSequencer(env.STORE_SEQUENCER),
    cache: cloudflareCache(env.CACHE_DB),
    rateLimiter: cloudflareRateLimiter(env),
    live: cloudflareLive(env.STORE_HUB),
    realtime: cloudflareRealtime(env.STORE_HUB),
    notifications: env.NOTIFICATIONS
      ? cloudflareQueue(env.NOTIFICATIONS, NOTIFICATION_RETRY)
      : undefined,
    lane:
      env.FISCAL_LANE && env.SHOPPER_SDC_URL && env.SHOPPER_SDC_KEY
        ? cloudflareLane(env.FISCAL_LANE)
        : undefined,
    blobs: (
      await cloudflareBlobs(env.BLOBS, {
        imports: env.IMPORTS,
        baseUrl: env.SHOPPER_AUTH_URL,
        secret: new TextEncoder().encode(env.SHOPPER_AUTH_SECRET),
        receipts: env.RECEIPTS,
        objectStorage: s3(env, env.SHOPPER_S3_BUCKET),
        receiptsObjectStorage: s3(env, env.SHOPPER_S3_RECEIPTS_BUCKET),
        releaseObjectStorage: s3(env, env.SHOPPER_S3_RELEASES_BUCKET),
      })
    ).blobs,
    renderer: env.BROWSER ? cloudflareRenderer(env.BROWSER) : undefined,
    secret: env.SHOPPER_AUTH_SECRET,
    baseURL: env.SHOPPER_AUTH_URL,
    bootstrapToken: env.SHOPPER_BOOTSTRAP_TOKEN,
    clientIP: request.headers.get("CF-Connecting-IP") ?? undefined,
    priceChange: cloudflareLauncher(env.PRICE_CHANGE),
    momoPayment:
      env.MOMO_PAYMENT && env.PAYSTACK_SECRET_KEY
        ? cloudflareLauncher(env.MOMO_PAYMENT)
        : undefined,
    momoRefund:
      env.MOMO_REFUND && env.PAYSTACK_SECRET_KEY ? cloudflareLauncher(env.MOMO_REFUND) : undefined,
    paystackSecret: env.PAYSTACK_SECRET_KEY,
    // Payouts go through subaccounts under Shopper's own Paystack account.
    platform: env.SHOPPER_PLATFORM_ORG ? { orgSlug: env.SHOPPER_PLATFORM_ORG } : undefined,
    kyb: env.PAYSTACK_SECRET_KEY
      ? createPaystack({ secretKey: env.PAYSTACK_SECRET_KEY, baseUrl: env.PAYSTACK_BASE_URL })
      : undefined,
    hubtel: cloudflareHubtel(env),
    settlements:
      env.SETTLEMENT && env.PAYSTACK_SECRET_KEY ? cloudflareLauncher(env.SETTLEMENT) : undefined,
    approvals: env.APPROVAL ? cloudflareLauncher(env.APPROVAL) : undefined,
    billing: env.BILLING ? cloudflareLauncher(env.BILLING) : undefined,
    renewal: env.RENEWAL ? cloudflareLauncher(env.RENEWAL) : undefined,
    authFlows: env.AUTH_FLOWS ? cloudflareLauncher(env.AUTH_FLOWS) : undefined,
    onboarding: env.ONBOARDING_FLOWS ? cloudflareLauncher(env.ONBOARDING_FLOWS) : undefined,
    kyc:
      env.KYC_FLOWS && env.ARKESEL_API_KEY && env.ARKESEL_SENDER
        ? cloudflareLauncher(env.KYC_FLOWS)
        : undefined,
    archiveExports: env.ARCHIVE_EXPORT ? cloudflareLauncher(env.ARCHIVE_EXPORT) : undefined,
    archiveImports: env.ARCHIVE_IMPORT ? cloudflareLauncher(env.ARCHIVE_IMPORT) : undefined,
    storeDays: env.STORE_DAY ? cloudflareLauncher(env.STORE_DAY) : undefined,
    orderFlows: env.ORDER_FLOWS ? cloudflareLauncher(env.ORDER_FLOWS) : undefined,
    orderReviews: env.ORDER_REVIEWS ? cloudflareLauncher(env.ORDER_REVIEWS) : undefined,
    orderPayments:
      env.ORDER_PAYMENTS && env.PAYSTACK_SECRET_KEY
        ? cloudflareLauncher(env.ORDER_PAYMENTS)
        : undefined,
    paystack: env.PAYSTACK_SECRET_KEY
      ? createPaystack({ secretKey: env.PAYSTACK_SECRET_KEY, baseUrl: env.PAYSTACK_BASE_URL })
      : undefined,
    stockHolds: env.STOCK_HOLD ? cloudflareStockHolds(env.STOCK_HOLD) : undefined,
    linkSecret: env.SHOPPER_LINK_SECRET,
    minTillVersion: env.SHOPPER_MIN_TILL_VERSION,
    licenceSigningKey: env.SHOPPER_LICENCE_SIGNING_KEY,
    publicOnboarding: true,
    turnstile: env.TURNSTILE_SECRET_KEY ? cloudflareTurnstile(env.TURNSTILE_SECRET_KEY) : undefined,
  }).catch(async (error: unknown) => {
    await connection.close();
    throw error;
  });
  if (!response.body) {
    await connection.close();
    return cloudflareResponse(response);
  }
  // A streamed body (the audit CSV) still queries as the client reads: close once it ends or is cancelled.
  const { readable, writable } = new TransformStream();
  void response.body
    .pipeTo(writable)
    .catch(() => undefined)
    .finally(() => connection.close());
  return cloudflareResponse(
    new Response(readable, {
      status: response.status,
      statusText: response.statusText,
      headers: response.headers,
    }),
  );
}
