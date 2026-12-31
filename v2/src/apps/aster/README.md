# Aster

Customer marketplace and shopping with Inertia.Net SSR and SPA navigation.

The landing page lists shops with a public catalogue. Open a shop at `/shop/{slug}`. Customer sessions, baskets and orders belong here. The server maps the customer routes in [Program.cs](Program.cs) and [Pages](Pages/). React pages live in [ClientApp/pages](ClientApp/pages/).

Build the client with `bun install --frozen-lockfile && bun run build`. Build the renderer with `bun run build:ssr`, then run `bun run ssr` with Node available. Set `SHOPPER_SSR_URL=http://127.0.0.1:13714` on Aster. Keep the renderer private. If rendering is unavailable, the browser loads the SPA. In development, `bun run dev` handles both builds.

Use `SHOPPER_STOREFRONT_ORIGIN` for customer payment callbacks and review links. The optional `SHOPPER_SHOP_URL` redirects links from the previous storefront.

[Integration tests](../../../tests/apps/aster) · [Run locally](../../../README.md#develop)
