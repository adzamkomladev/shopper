---
name: release
description: Ship a Shopper release to staging or production (cloud Workers and/or the on-prem box), including migrations and version bumps. Use when the user asks to deploy, release, or cut a version.
---

# Release

Follow `docs/engineering/deployment.md`. Confirm with the user before every deploy command: deploys
are outward-facing.

1. Confirm CI is green on the release commit, and that the version in `package.json` is bumped. Never
   hard-code versions.
2. Review the pending migrations for expand/contract safety, idempotency and lock time.
3. Build and deploy staging (`vp -C apps/edge run build:staging`, then `deploy:staging`). Smoke-test a
   sale, till sync and the Z-report.
4. Production: gradual deployment of the Worker version. Watch Workers Logs and Traces. Note the
   rollback version.
5. Box: run the `Release box` workflow from the release tag (signed installer and update bundle as the run's
   artifact), smoke-test the bundle on the staging box (Billing → Updates), then upload those same files to the
   tag's GitHub release. Never rebuild a published version.
6. Write plain-language release notes for owners.
