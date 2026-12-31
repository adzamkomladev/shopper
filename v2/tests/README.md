# Shopper.Tests

One xUnit runner builds both native hosts and discovers the C# tests under this directory.
Place a test beside the matching path in the test tree. For example, a change to
`src/lib/sync/ServerTrust.cs` belongs with `tests/lib/sync/ServerTrustTests.cs`.

- `apps/` exercises Iris over HTTP, Lily through the native till and Aster through Playwright.
- `lib/` covers the six shared libraries. File cross-project scenarios under the behavior they verify.
- `support/` holds shared drivers and disposable shop setup. `fixtures/` contains recorded inputs.
- `deploy/` checks the installed package and container. `LayoutTests.cs` checks project boundaries.

Follow the [setup instructions](../README.md#test) from `v2/`. Run a single class with
`dotnet run -c Release --project tests -- -class '*ServerTrustTests'`.
See [conditional tests](../docs/day4/verification.md) for Chromium, native displays and published builds.

Keep existing C# namespaces stable when moving suites. The Windows printer workflow and
external test filters select cases by fully qualified name.
