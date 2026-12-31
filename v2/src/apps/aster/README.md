# Aster

Customer marketplace and shopping with Inertia.Net SSR and SPA navigation.

The landing page lists shops with a public catalogue. Open a shop at `/shop/{slug}`. Customer sessions, baskets and orders belong here. The server maps the customer routes in [Program.cs](Program.cs) and [Pages](Pages/). React pages live in [ClientApp/pages](ClientApp/pages/).

Run `bun install --frozen-lockfile && bun run build` before building or publishing Aster. Vite builds the browser assets and a private `ssr/embedded.js` bundle. Both use the same React pages. The browser uses `@inertia-dotnet/client` for prop handling and Vite discovery.

## Rendering

Inertia.Net runs one embedded QuickJS worker. Aster prewarms `/` at startup and renews configured pages automatically. Set `SHOPPER_SSR_PREWARM` to comma-separated paths such as `/shop/makola,/shop/kaneshie`. Product paths of the form `/shop/{slug}/products/{uuid}` also work. Use paths without a query string. Check `/health/ssr` for prewarm readiness before routing traffic.

The marketplace, shop home and product pages use a per-process FusionCache with a 64 MiB render budget for anonymous requests without a basket or shopper session cookie. Query strings, category pages and private pages bypass this cache. Aster still loads current data on each visit. For identical page JSON, HTML stays fresh for five minutes and can be served for five more minutes while QuickJS refreshes it.

On a miss, including after a price or stock change, render-behind sends the SPA shell with current data immediately and prepares HTML in the background. Visitors with JavaScript disabled need a warm entry on these pages. During development, `bun run dev` provides live rendering through Vite. Stop Vite and run `bun run build` to test the embedded renderer locally.

Use `SHOPPER_STOREFRONT_ORIGIN` for customer payment callbacks and review links. The optional `SHOPPER_SHOP_URL` redirects links from the previous storefront.

[Integration tests](../../../tests/apps/aster) · [Run locally](../../../README.md#develop)
