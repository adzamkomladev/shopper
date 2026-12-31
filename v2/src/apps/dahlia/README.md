# Dahlia

Platform administration in an Inertia.Net SPA.

Dahlia serves the operator console at `/platform`. [Operators.cs](Pages/Operators.cs) checks the platform organisation and permissions before exposing tenant reviews, releases or relay management. Configure `SHOPPER_PLATFORM_ORG` with the platform organisation ID. Store and branch administrators use Iris or Lily.

The React SPA uses `@inertia-dotnet/client` for prop handling and Vite discovery.

Run `bun install --frozen-lockfile && bun run build` before building the host. Keep this origin and its cookie keys separate from customer and merchant traffic.

[Integration tests](../../../tests/apps/dahlia) · [Run locally](../../../README.md#develop)
