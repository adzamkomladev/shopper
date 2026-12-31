# Day 4 · Workflow coverage

The table maps the 21 deployed binding families to the affected path and its integration evidence. The test names
refer to classes under `v2/tests/Shopper.Tests`. Use the run results in the Day 4 evidence bundle when deciding
which cases actually ran. A completed local case does not qualify every external handover in its family.

| Wave | Family | Path exercised | Integration evidence | Boundary |
| --- | --- | --- | --- | --- |
| A | Price change | Current and dated shop prices, branch overrides, stale edits and wake after restart | PriceDraftTests, PriceTests, OneProcessTests | A branch price takes precedence. Existing clients can omit the expected version. |
| A | Statements | Monthly schedule, revocable links, PDF attachment and delivery | StatementScheduleTests, StatementDeliveryTests | Provider receipt in a local simulator cannot confirm delivery to a phone or inbox. |
| A | Archive export | Inventory, signed download and document checks | ArchiveExportTests, ArchiveDownloadTests, ArchiveReceiptTests | Use the transfer service for a move. |
| A | Audit anchor | Day close, scheduled chain anchor, shop and till history verification | StoreDayTests, ManagementIntegrityTests | Only received records can be checked. |
| B | Auth | Signup link, invitation issue, one-time acceptance, cancellation and expiry | AuthFlowTests, SignupTests, ManagementInvitationTests | Local mail capture. Keep v1-owned waits on v1. |
| B | Onboarding | Provisioning, abandonment, first sale and restart | OnboardingFlowTests | No production identity or provisioning service. |
| B | KYB | Business evidence checks, correction and lapse | VerificationFlowTests, ManagementKybSubmissionTests, ManagementKybDraftTests | Local storage and bank fixtures. Live review needs a configured office. |
| B | KYC | Start a credit or role case, verify a text code, capture masked ID, decide, expire and wake | ManagementIdentityCaptureTests, VerificationFlowTests, ManagementIdentityTests, ManagementIdentityWorkflowTests | Keep existing v1 waits with their owner. SMS uses a local provider in the lab. |
| B | Customer account | Balance events, wake and ownership | AccountWorkflowTests, LegacyWakeTests | Test accounts only. |
| B | Approval | Matching operation, decision and branch restriction | ApprovalTests, ApprovalScopeTests | A real supervised return still needs till and operator checks. |
| B | Order review | Completion, invitation, one review and moderation | CommerceFlowTests, ShopReviewTests, ManagementOrderTests | No real messages sent. |
| C | Store day | Closing timer, journal versus Z totals and uncovered registers | StoreDayTests, StoreDaySummaryTests | Reconcile late uploads and shifts across midnight. |
| C | Online order | Hold expiry, cancellation, pickup and delivery, short picks, substitutions, paid decline and reversal | OrderFlowTests, ManagementOrderTests, ManagementDeliveryTests, ManagementCompensationTests, ManagementShortageTests, ManagementShortageSubstitutionTests | Use the original service for relay fulfilment and earlier waits. |
| C | Archive import | Preflight, imported state, one-use device claim and fencing | ImportPreflightTests, MoveFiscalTests | Preflight stops at signature_required. The v1 migration suite tests signed moves on upgraded peers. V2 tests seed imported records for the move protocol. |
| C | Fiscal archive | Hourly schedule, recovery and restart at a departed store | FiscalArchiveTests, FiscalArchiveStartTests, FiscalRecoveryTests, MoveFiscalTests | Transferred registered bundles in both directions. Physical fiscal equipment still needs qualification. |
| D | MoMo payment | Interrupted submission, callback, replay and v1 ownership | InterruptedPaymentTests, MomoBoxTests, PaystackWebhookTests, LegacyWakeTests | Local provider and signed fixture events. |
| D | MoMo refund | Interrupted refund and original reference | InterruptedPaymentTests, LegacyWakeTests | No live provider reversal. |
| D | Settlement | Repeated failure, eventual success and reconciliation | SettlementTests | Test gateway only. |
| D | Order payment | Collection, paid sale and late payment after cancellation | CommerceFlowTests, ShopPaymentTests | A local provider models the payment. |
| D | Billing | Monthly invoice, five checkout attempts, callback replay and pending recovery | BillingStartupTests, BillingRetryTests, LegacyBillingCallbackTests, BillingRecoveryTests | Check the stored reference, amount and currency. Never take over an existing v1 wait. |
| D | Renewal | Existing paid licence, renewal, callback and restarted service | CommerceFlowTests, BillingStartupTests, LegacyBillingCallbackTests | Test issuer and gateway. A production activation still needs verification. |

## Box work outside the edge binding list

| Task | Local implementation or owner | Evidence and remaining work |
| --- | --- | --- |
| Move a shop or return it to a box | V1 move workflow, v2 departure fence and signed device relocation | Local transfer tests cover both directions and recovery of pending sales. Keep the existing transfer engine and source lock until authority is certain. |
| Publish availability to the cloud relay | Existing box relay publisher, v2 online settings and operator controls | Check the configured buffer and tenant access. Distribution to a separately deployed relay has not been qualified. |
| Collect, refund and notify | CollectOrder, ReturnOrderPayment, OrderText, OrderMail, BillingMail, ShopCode, IdentityCode, VerificationMail, DeliverStatement | Shop, callback, identity, signup, invitation and billing cases use local providers. Physical delivery and per-handler failure recovery remain unverified. |
| Tell connected clients and wake timed work | StoreChangedJob, OpenPriceWindowJob, WakeAccountJob, StartDayJob | OneProcessTests exercises the hub and a timer after a process restart. Account and day tests cover the business effects. |
| Route decisions, callbacks and retries | MomoMovedJob, MomoRefundMovedJob, RefreshSettlementJob, OrderMovedJob, WakeFiscalJob, ApprovalMovedJob, CaseMovedJob | Check the corresponding workflow cases above. Follow the existing owner for a legacy key. |
| Schedule exports, preflight and fiscal hours | StartExportJob, CheckImportJob, ArchiveHourJob | Signed downloads and retained transfers have separate checks. |

The last four rows account for all 23 job registrations in `Shopper.Jobs/JobsSetup.cs`. They do not form a second
set of edge bindings. Verify the business result, audit and outstanding work after restarting the single box
process. Do not rely on the presence of a registered handler as proof of delivery.
