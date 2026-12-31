# Hosted services

Use separate origins for the marketplace, merchant portal, platform console and API. [Caddyfile](Caddyfile) shows the HTTPS routes for a single host. Keep the worker, renderer, PostgreSQL and service ports private. Lily uses the API origin for both HTTP and SignalR. Iris uses its own origin for live updates.

| Service | Local port | Public setting |
| --- | --- | --- |
| Aster | 5180 | `SHOPPER_STOREFRONT_ORIGIN` |
| Iris | 5181 | `SHOPPER_PUBLIC_ORIGIN` |
| Dahlia | 5182 | `SHOPPER_ADMIN_ORIGIN` |
| Poppy | 5183 | `SHOPPER_API_ORIGIN` |
| Lotus | 5184 | Internal health endpoint |
| Violet | 5185 | Routed through Iris and Poppy |
| Aster renderer | 13714 | Internal `SHOPPER_SSR_URL` |

## Build

Run from `v2/` with Bun and the .NET 10 SDK. Install the .NET 10 ASP.NET Core runtime and Node on the target host.

```bash
for app in aster iris dahlia; do
  (cd "src/apps/$app" && bun install --frozen-lockfile && bun run build)
done
(cd src/apps/aster && bun run build:ssr)
for app in aster iris dahlia poppy lotus violet; do
  dotnet publish "src/apps/$app" -c Release -o "out/$app"
done
cp -R src/apps/aster/ssr out/aster/
```

## Configure and start

- Set `SHOPPER_DATABASE` to the same PostgreSQL 18 database for the six .NET processes. Keep box databases separate. Violet needs a session connection for LISTEN. Start Lotus first on a new database so migrations finish before traffic arrives.
- Use HTTPS origins without a path. Configure Caddy with all four public settings. Set the merchant and storefront origins on services that generate links, including Lotus. Configure the API origin on Iris and the platform organisation ID in `SHOPPER_PLATFORM_ORG` on Dahlia.
- Give Iris and Violet the same persistent `SHOPPER_KEYS` directory. Use separate key directories for Aster and Dahlia. Share `SHOPPER_LINK_SECRET` between services generating and validating links. Supply mail, SMS, payment and storage credentials only where used.
- Start the bundled renderer with `node out/aster/ssr/ssr.js`. Set `SHOPPER_SSR_URL=http://127.0.0.1:13714` on Aster.
- Run each published executable under a service manager using its port above. For example, run `out/poppy/poppy --urls http://127.0.0.1:5183`. Use Production as the environment. With Caddy as the only ingress and the processes bound to loopback, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` to preserve the HTTPS scheme and client address. Check `/health` on each private port, then start Caddy.
- Confirm the marketplace works with JavaScript disabled. Sign in through Iris, issue a till code and use the displayed shop address in Lily. Verify a price change reaches the till.

Only Lotus consumes the hosted job queue. The web applications and Poppy stage jobs in the transaction that changes the shop. Violet receives PostgreSQL notifications and delivers them to authorised listeners. Neither service is needed beside a local Rose installation.
