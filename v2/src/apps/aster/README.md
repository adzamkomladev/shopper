# Aster

Customer marketplace and shopping with Inertia.Net SSR and SPA navigation.

The landing page lists shops with a public catalogue. Open a shop at `/shop/{slug}`. Customer sessions, baskets and orders belong here. The server maps the customer routes in [Program.cs](Program.cs) and [Pages](Pages/). React pages live in [ClientApp/pages](ClientApp/pages/).

Run `bun install --frozen-lockfile && bun run build` before building or publishing Aster. Vite builds the browser assets and a private `ssr/embedded.js` bundle. Both use the same React pages. The browser uses `@inertia-dotnet/client` for prop handling and Vite discovery.

Inertia.Net renders the initial HTML inside Aster with four V8 workers. Set `SHOPPER_SSR_WORKERS` to an integer from 1 to 64 to tune concurrency. V8 supports Linux x64 with glibc 2.39 or newer and Windows x64 or arm64. If rendering fails, Inertia falls back to the SPA. During local development, `bun run dev` provides live rendering through Vite. Stop Vite and run `bun run build` to test the embedded renderer locally.

Use `SHOPPER_STOREFRONT_ORIGIN` for customer payment callbacks and review links. The optional `SHOPPER_SHOP_URL` redirects links from the previous storefront.

[Integration tests](../../../tests/apps/aster) · [Run locally](../../../README.md#develop)
