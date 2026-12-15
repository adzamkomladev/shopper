import type { cloudflareQueue } from "../queue";

export interface BillingEnvironment {
  HYPERDRIVE: Hyperdrive;
  NOTIFICATIONS?: Parameters<typeof cloudflareQueue>[0];
  PAYSTACK_SECRET_KEY?: string;
  PAYSTACK_BASE_URL?: string;
}
