import { bindings, defineConfig, exports, triggers } from "cf/config";

const accountId = "bd9ef997b398c9aeeee8ac3d3618efdc";
// Hyperdrive and D1 ids are account infrastructure identifiers, not secrets.
const ids = {
  dev: {
    hyperdrive: "dd6330074f7e4d0abbc989ad2028e72c",
    d1: "2485dba5-588e-49e3-8bf5-bd2cd5fbce16",
  },
  staging: {
    hyperdrive: "dfa4e3a17ca546ed8213ed257912db3f",
    d1: "44230678-333c-446c-af51-22fe0c8eb20e",
  },
  // Filled when production is provisioned (docs/pilot/cutover.md); deploy.ts refuses a build without them.
  production: {
    hyperdrive: "c6f5172419c14142abace7482a17340c",
    d1: "9451f586-2b64-4804-8eb2-ff31ac659a69",
  },
} as const;
const localPostgres = "postgresql://shopper:shopper_dev_only@127.0.0.1:5432/shopper";
// Credentials stay secrets; everything else the S3 signer needs is plain configuration.
const secrets = [
  "SHOPPER_AUTH_SECRET",
  "SHOPPER_AUTH_URL",
  "SHOPPER_LINK_SECRET",
  "MAILEROO_API_KEY",
  "MAILEROO_FROM",
  "PAYSTACK_SECRET_KEY",
  "ARKESEL_API_KEY",
  "SHOPPER_S3_ACCESS_KEY_ID",
  "SHOPPER_S3_SECRET_ACCESS_KEY",
];
// Hubtel is optional. A declared secret is required at deploy, so only dev declares these (dev
// loads declared keys alone from .dev.vars); deployed, `cf secret put` binds them undeclared.
const hubtel = ["HUBTEL_CLIENT_ID", "HUBTEL_CLIENT_SECRET", "HUBTEL_MERCHANT_ACCOUNT"];

export default defineConfig(({ mode }) => {
  // A plain `vite build` already runs in mode "production", so the production release builds as "prod".
  const stage = mode === "staging" ? "staging" : mode === "prod" ? "production" : "dev";
  const name = `shopper-edge-${stage}`;
  const workflow = (flow: string) => `shopper-${flow}-${stage}`;
  const bindWorkflow = (flow: string, exportName: string) =>
    bindings.workflow({ name: workflow(flow), worker: name, exportName });
  const remoteInDev = stage === "dev" ? { dev: { remote: true } } : {};
  return {
    accountId,
    worker: {
      name,
      entrypoint: "src/index.ts",
      compatibilityDate: "2026-10-05",
      compatibilityFlags: ["nodejs_compat"],
      observability: { enabled: true, traces: { enabled: true } },
      ...(stage === "staging"
        ? { workersDev: true, domains: ["shopper-api-staging.temtem.dev"] }
        : {}),
      ...(stage === "production" ? { domains: ["shopper-api.temtem.dev"] } : {}),
      // Failed notifications retry five times, then land in the dead-letter queue. The config
      // loader cannot import workspace packages; edge.test.ts pins these to NOTIFICATION_RETRY.
      triggers: [
        triggers.queue({
          name: `shopper-notifications-${stage}`,
          deadLetterQueue: `shopper-notifications-dlq-${stage}`,
          maxRetries: 5,
          retryDelay: 60,
          maxBatchSize: 10,
        }),
        // The one daily watchdog: 23:59 UTC is Accra's end of day all year (no DST).
        triggers.scheduled({ schedule: "59 23 * * *" }),
      ],
      env: {
        // Tills below it update before their next shift; empty is no minimum. Raise it per environment.
        SHOPPER_MIN_TILL_VERSION: bindings.text(""),
        // The online store's public origin (apps/shop/cloudflare.config.ts), for review links in texts.
        SHOPPER_SHOP_URL: bindings.text(
          {
            dev: "http://localhost:5175",
            staging: "https://shopper-shop-staging.temtem.dev",
            production: "https://shopper-shop.temtem.dev",
          }[stage],
        ),
        CACHE_DB: bindings.d1({ name: `shopper-cache-${stage}`, id: ids[stage].d1 }),
        HYPERDRIVE: bindings.hyperdrive({
          id: ids[stage].hyperdrive,
          dev: { connectionString: localPostgres },
        }),
        BLOBS: bindings.r2({ name: `shopper-assets-${stage}` }),
        IMPORTS: bindings.r2({ name: `shopper-imports-${stage}`, ...remoteInDev }),
        RECEIPTS: bindings.r2({ name: `shopper-receipts-${stage}`, ...remoteInDev }),
        NOTIFICATIONS: bindings.queue({ name: `shopper-notifications-${stage}` }),
        // One binding per RatePolicy; edge.test.ts pins each budget to ratePolicies.
        RATE_AUTH: bindings.rateLimit({ namespace: "2601", simple: { limit: 5, period: 10 } }),
        RATE_PUBLIC: bindings.rateLimit({ namespace: "2602", simple: { limit: 30, period: 10 } }),
        RATE_ENROL: bindings.rateLimit({ namespace: "2603", simple: { limit: 10, period: 60 } }),
        RATE_CASHIER: bindings.rateLimit({ namespace: "2604", simple: { limit: 20, period: 60 } }),
        RATE_OTP: bindings.rateLimit({ namespace: "2605", simple: { limit: 10, period: 60 } }),
        RATE_CHECKOUT: bindings.rateLimit({ namespace: "2606", simple: { limit: 5, period: 60 } }),
        STORE_SEQUENCER: bindings.durableObject({ worker: name, exportName: "StoreSequencer" }),
        STORE_HUB: bindings.durableObject({ worker: name, exportName: "StoreHub" }),
        FISCAL_LANE: bindings.durableObject({ worker: name, exportName: "FiscalLane" }),
        STOCK_HOLD: bindings.durableObject({ worker: name, exportName: "StockHold" }),
        PRICE_CHANGE: bindings.workflow({
          name: workflow("price-change"),
          worker: name,
          exportName: "PriceChangeWorkflow",
        }),
        AUTH_FLOWS: bindings.workflow({
          name: workflow("auth-flow"),
          worker: name,
          exportName: "AuthWorkflow",
        }),
        ONBOARDING_FLOWS: bindings.workflow({
          name: workflow("onboarding"),
          worker: name,
          exportName: "OnboardingWorkflow",
        }),
        KYB_FLOWS: bindings.workflow({
          name: workflow("kyb"),
          worker: name,
          exportName: "KybWorkflow",
        }),
        KYC_FLOWS: bindings.workflow({
          name: workflow("kyc"),
          worker: name,
          exportName: "KycWorkflow",
        }),
        ACCOUNT_FLOWS: bindings.workflow({
          name: workflow("account"),
          worker: name,
          exportName: "AccountWorkflow",
        }),
        STATEMENT_FLOWS: bindings.workflow({
          name: workflow("statements"),
          worker: name,
          exportName: "StatementWorkflow",
        }),
        ARCHIVE_EXPORT: bindings.workflow({
          name: workflow("archive-export"),
          worker: name,
          exportName: "ArchiveExportWorkflow",
        }),
        ARCHIVE_IMPORT: bindings.workflow({
          name: workflow("archive-import"),
          worker: name,
          exportName: "ArchiveImportWorkflow",
        }),
        FISCAL_ARCHIVE: bindings.workflow({
          name: workflow("fiscal-archive"),
          worker: name,
          exportName: "FiscalArchiveWorkflow",
        }),
        AUDIT_ANCHOR: bindings.workflow({
          name: workflow("audit-anchor"),
          worker: name,
          exportName: "AuditAnchorWorkflow",
        }),
        STORE_DAY: bindings.workflow({
          name: workflow("store-day"),
          worker: name,
          exportName: "StoreDayWorkflow",
        }),
        MOMO_PAYMENT: bindings.workflow({
          name: workflow("momo-payment"),
          worker: name,
          exportName: "MomoPaymentWorkflow",
        }),
        MOMO_REFUND: bindings.workflow({
          name: workflow("momo-refund"),
          worker: name,
          exportName: "MomoRefundWorkflow",
        }),
        SETTLEMENT: bindings.workflow({
          name: workflow("settlement"),
          worker: name,
          exportName: "SettlementWorkflow",
        }),
        APPROVAL: bindings.workflow({
          name: workflow("approval"),
          worker: name,
          exportName: "ApprovalWorkflow",
        }),
        ORDER_FLOWS: bindings.workflow({
          name: workflow("online-order"),
          worker: name,
          exportName: "OnlineOrderWorkflow",
        }),
        ORDER_PAYMENTS: bindings.workflow({
          name: workflow("order-payment"),
          worker: name,
          exportName: "OrderPaymentWorkflow",
        }),
        ORDER_REVIEWS: bindings.workflow({
          name: workflow("order-review"),
          worker: name,
          exportName: "OrderReviewWorkflow",
        }),
        BILLING: bindWorkflow("billing", "BillingWorkflow"),
        RENEWAL: bindWorkflow("renewal", "RenewalWorkflow"),
        BROWSER: bindings.browser({}),
        SHOPPER_S3_BUCKET: bindings.text(`shopper-imports-${stage}`),
        SHOPPER_S3_RECEIPTS_BUCKET: bindings.text(`shopper-receipts-${stage}`),
        SHOPPER_S3_RELEASES_BUCKET: bindings.text(
          stage === "production" ? "shopper-releases" : `shopper-releases-${stage}`,
        ),
        SHOPPER_S3_ENDPOINT: bindings.text(`https://${accountId}.r2.cloudflarestorage.com`),
        SHOPPER_S3_REGION: bindings.text("auto"),
        // The registered Arkesel sender ID (11 characters at most).
        ARKESEL_SENDER: bindings.text("Shopper"),
        ...Object.fromEntries(
          [...secrets, ...(stage === "dev" ? hubtel : [])].map((secret) => [
            secret,
            bindings.secret(),
          ]),
        ),
        ...(stage === "dev" ? { SHOPPER_BOOTSTRAP_TOKEN: bindings.secret() } : {}),
      },
      // Declarative exports, not migrations: staging was first deployed with `exports` and
      // Cloudflare refuses to switch a Worker back to migrations (code 100403).
      exports: {
        StoreSequencer: exports.durableObject({ storage: "sqlite" }),
        StoreHub: exports.durableObject({ storage: "sqlite" }),
        FiscalLane: exports.durableObject({ storage: "sqlite" }),
        StockHold: exports.durableObject({ storage: "sqlite" }),
        PriceChangeWorkflow: exports.workflow({ name: workflow("price-change") }),
        AuthWorkflow: exports.workflow({ name: workflow("auth-flow") }),
        MomoPaymentWorkflow: exports.workflow({ name: workflow("momo-payment") }),
        KycWorkflow: exports.workflow({ name: workflow("kyc") }),
        AccountWorkflow: exports.workflow({ name: workflow("account") }),
        StatementWorkflow: exports.workflow({ name: workflow("statements") }),
        ArchiveExportWorkflow: exports.workflow({ name: workflow("archive-export") }),
        ArchiveImportWorkflow: exports.workflow({ name: workflow("archive-import") }),
        FiscalArchiveWorkflow: exports.workflow({ name: workflow("fiscal-archive") }),
        AuditAnchorWorkflow: exports.workflow({ name: workflow("audit-anchor") }),
        StoreDayWorkflow: exports.workflow({ name: workflow("store-day") }),
        MomoRefundWorkflow: exports.workflow({ name: workflow("momo-refund") }),
        SettlementWorkflow: exports.workflow({ name: workflow("settlement") }),
        ApprovalWorkflow: exports.workflow({ name: workflow("approval") }),
        BillingWorkflow: exports.workflow({ name: workflow("billing") }),
        RenewalWorkflow: exports.workflow({ name: workflow("renewal") }),
        OnboardingWorkflow: exports.workflow({ name: workflow("onboarding") }),
        KybWorkflow: exports.workflow({ name: workflow("kyb") }),
        OnlineOrderWorkflow: exports.workflow({ name: workflow("online-order") }),
        OrderReviewWorkflow: exports.workflow({ name: workflow("order-review") }),
        OrderPaymentWorkflow: exports.workflow({ name: workflow("order-payment") }),
      },
    },
  };
});
