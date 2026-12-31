# Shopper.Tests

One xUnit runner builds the v2 apps and discovers the C# tests under this directory.
Place a test beside the matching path in the test tree. For example, a change to
`src/lib/sync/ServerTrust.cs` belongs with `tests/lib/sync/ServerTrustTests.cs`.

- `apps/` exercises Aster's storefront, Iris's back office, Dahlia's platform console, Lily's
  native desktop, Rose's self-hosted box and the hosted Poppy, Lotus and Violet processes.
- `hosted/` contains scenarios that span the storefront, back office and platform console.
- `lib/` covers the shared libraries. File cross-project scenarios under the behavior they verify.
- `support/` holds shared drivers and disposable shop setup. `fixtures/` contains recorded inputs.
- `deploy/` checks the installed package and container. `LayoutTests.cs` checks project boundaries.

Follow the setup instructions from `v2/`. Run a single class with
`dotnet run -c Release --project tests -- -class '*ServerTrustTests'`.
See the conditional tests for Chromium, native displays and published builds.
[Setup instructions](../README.md#test) · [Conditional tests](../docs/day4/verification.md)

The browser harness runs Aster, Iris and Dahlia on their own origins with a shared disposable
database. When running hosted Playwright specs manually, set `SHOPPER_STOREFRONT`,
`SHOPPER_HOSTED` and `SHOPPER_ADMIN` to those origins. The harness also sets up the fake
payment provider and mail and SMS inboxes.

Keep existing C# namespaces stable when moving suites. The Windows printer workflow and
external test filters select cases by fully qualified name.
