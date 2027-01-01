# Aster

Customer marketplace and shopping with Inertia.Net SSR and SPA navigation.

The landing page lists shops with a public catalogue. Open a shop at `/shop/{slug}`. Customer sessions, baskets and orders belong here. The server maps the customer routes in [Program.cs](Program.cs) and [Pages](Pages/). React pages live in [ClientApp/pages](ClientApp/pages/).

Run `bun install --frozen-lockfile && bun run build` before building or publishing Aster. Vite builds the browser assets and a private `ssr/embedded.js` bundle. Both use the same React pages. The browser uses `@inertia-dotnet/client` for prop handling and Vite discovery.

## Rendering

Inertia.Net runs one embedded QuickJS worker. At startup Aster prewarms `/` and renews it automatically. Check `/health/ssr` before routing traffic. Readiness depends only on the marketplace.

Every minute each Aster instance ranks shops by anonymous visits to cacheable shop and product pages over the last 15 one-minute intervals. Inertia navigation counts too. The instance keeps aggregate counts by canonical shop slug in memory and starts fresh on restart. Warmup requests never count as visits.

Aster warms the 50 busiest shop homepages in the background, one at a time, and revisits them every minute while they stay popular. Fresh HTML is reused. The `X-Shopper-Popular-Shops` header on `/health/ssr` reports how many shops the last completed pass selected, including any whose render failed. Other shop and product pages warm on demand through render-behind.

The marketplace, shop home and product pages use a per-process FusionCache with a 64 MiB render budget for anonymous requests without a basket or shopper session cookie. Query strings, category pages and private pages bypass this cache. Aster still loads current data on each visit. For identical page JSON, HTML stays fresh for one hour. For the next ten minutes, Aster can serve the stale HTML while QuickJS refreshes it in the background.

On a miss, including after a price or stock change, render-behind sends the SPA shell with current data immediately and prepares HTML in the background. Visitors with JavaScript disabled need a warm entry on these pages. During development, `bun run dev` provides live rendering through Vite. Stop Vite and run `bun run build` to test the embedded renderer locally.

Use `SHOPPER_STOREFRONT_ORIGIN` for customer payment callbacks and review links. The optional `SHOPPER_SHOP_URL` redirects links from the previous storefront.

[Integration tests](../../../tests/apps/aster) · [Run locally](../../../README.md#develop)
