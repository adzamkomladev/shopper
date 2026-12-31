# Iris

Merchant signup, subscriptions, licences, archive exports and back office in an Inertia.Net SPA.

Owners and managers use Iris to manage shops, branches, people, stock and finances. Staff permissions determine which commands are available. See [the staff routes](../../lib/server/Pages/PagesSetup.cs) and [the React pages](ClientApp/pages/). The same client is packaged with Rose for local shops.

The React SPA uses `@inertia-dotnet/client` for prop handling and Vite discovery and its SignalR transport for live updates.

Run `bun install --frozen-lockfile && bun run build` before building the host. Configure `SHOPPER_PUBLIC_ORIGIN` for registration links and `SHOPPER_API_ORIGIN` for the address displayed on **Tills**. Route `/inertia-live` to Violet. The two processes must share the same persistent `SHOPPER_KEYS` directory.

[Integration tests](../../../tests/apps/iris) · [Run locally](../../../README.md#develop)
