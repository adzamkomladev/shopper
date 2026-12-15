import type { RatePolicy } from "@shopper/ports";
import type { cloudflareQueue } from "../queue";
import type { cloudflareRenderer } from "../renderer";
import type { cloudflareLauncher, cloudflareLoopLauncher } from "../launcher";
import type { cloudflareLive } from "../live";
import type { cloudflareSequencer } from "../sequencer";
import type { cloudflareLane } from "../lane";
import type { cloudflareStockHolds } from "../holds";

export interface AuthEnvironment {
  SHOPPER_S3_ENDPOINT?: string;
  SHOPPER_S3_BUCKET?: string;
  SHOPPER_S3_RECEIPTS_BUCKET?: string;
  SHOPPER_S3_RELEASES_BUCKET?: string;
  SHOPPER_S3_ACCESS_KEY_ID?: string;
  SHOPPER_S3_SECRET_ACCESS_KEY?: string;
  SHOPPER_S3_REGION?: string;
  SHOPPER_AUTH_SECRET?: string;
  SHOPPER_AUTH_URL?: string;
  SHOPPER_BOOTSTRAP_TOKEN?: string;
  SHOPPER_LINK_SECRET?: string;
  /** The customer shop's public origin, for the links in shoppers' texts; empty sends them without one. */
  SHOPPER_SHOP_URL?: string;
  MAILEROO_API_KEY?: string;
  MAILEROO_FROM?: string;
  MAILEROO_ENDPOINT?: string;
  SHOPPER_ENVIRONMENT?: string;
  PAYSTACK_SECRET_KEY?: string;
  PAYSTACK_BASE_URL?: string;
  HUBTEL_CLIENT_ID?: string;
  /** The licence issuer's Ed25519 private JWK: confirms on-prem box check-ins. */
  SHOPPER_LICENCE_SIGNING_KEY?: string;
  HUBTEL_CLIENT_SECRET?: string;
  HUBTEL_MERCHANT_ACCOUNT?: string;
  ARKESEL_API_KEY?: string;
  ARKESEL_SENDER?: string;
  ARKESEL_BASE_URL?: string;
  /** The GRA SDC; without both, VAT documents wait as pending and no lane runs. */
  SHOPPER_SDC_URL?: string;
  SHOPPER_SDC_KEY?: string;
  /** The code of the org whose members are Shopper staff; only the admin Worker sets it. */
  SHOPPER_PLATFORM_ORG?: string;
  /** Checks the shop sign-in form's Turnstile token; without it the check is off (set it on every deployed stage). */
  TURNSTILE_SECRET_KEY?: string;
  /** Tills below this version update before their next shift; empty means no minimum. */
  SHOPPER_MIN_TILL_VERSION?: string;
}

/** One Rate Limiting binding per policy, `RATE_<POLICY>`, each configured from `ratePolicies` in the edge config. */
export type RateLimitEnvironment = { [P in RatePolicy as `RATE_${Uppercase<P>}`]: RateLimit };

export interface CloudflareRuntimeEnvironment extends AuthEnvironment, RateLimitEnvironment {
  HYPERDRIVE: Hyperdrive;
  BLOBS: R2Bucket;
  IMPORTS: R2Bucket;
  RECEIPTS: R2Bucket;
  CACHE_DB: D1Database;
  STORE_SEQUENCER: Parameters<typeof cloudflareSequencer>[0];
  STORE_HUB: Parameters<typeof cloudflareLive>[0];
  PRICE_CHANGE: Parameters<typeof cloudflareLauncher>[0];
  NOTIFICATIONS?: Parameters<typeof cloudflareQueue>[0];
  MOMO_PAYMENT?: Parameters<typeof cloudflareLauncher>[0];
  AUTH_FLOWS?: Parameters<typeof cloudflareLauncher>[0];
  BROWSER?: Parameters<typeof cloudflareRenderer>[0];
  KYC_FLOWS?: Parameters<typeof cloudflareLauncher>[0];
  ARCHIVE_EXPORT?: Parameters<typeof cloudflareLauncher>[0];
  ARCHIVE_IMPORT?: Parameters<typeof cloudflareLauncher>[0];
  ACCOUNT_FLOWS?: Parameters<typeof cloudflareLoopLauncher>[0];
  STATEMENT_FLOWS?: Parameters<typeof cloudflareLoopLauncher>[0];
  FISCAL_LANE?: Parameters<typeof cloudflareLane>[0];
  STORE_DAY?: Parameters<typeof cloudflareLauncher>[0];
  MOMO_REFUND?: Parameters<typeof cloudflareLauncher>[0];
  SETTLEMENT?: Parameters<typeof cloudflareLauncher>[0];
  APPROVAL?: Parameters<typeof cloudflareLauncher>[0];
  BILLING?: Parameters<typeof cloudflareLauncher>[0];
  RENEWAL?: Parameters<typeof cloudflareLauncher>[0];
  ONBOARDING_FLOWS?: Parameters<typeof cloudflareLauncher>[0];
  KYB_FLOWS?: Parameters<typeof cloudflareLoopLauncher>[0];
  ORDER_FLOWS?: Parameters<typeof cloudflareLauncher>[0];
  ORDER_PAYMENTS?: Parameters<typeof cloudflareLauncher>[0];
  ORDER_REVIEWS?: Parameters<typeof cloudflareLauncher>[0];
  STOCK_HOLD?: Parameters<typeof cloudflareStockHolds>[0];
}

/** The shop Worker's bindings: the edge Worker that runs the API, reached through a service binding. */
export interface CloudflareShopEnvironment {
  API: Fetcher;
}
