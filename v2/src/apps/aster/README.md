# Aster

Aster is Shopper’s Inertia.Net application. The shop runs one native executable, `shopper`.
ASP.NET Core serves the React checkout, back office and public pages alongside the till API,
SignalR hub and Runwick worker.

## Follow a request

Start in [Program.cs](Program.cs). [Pages](Pages/) maps browser routes and builds page props.
[PagesSetup.cs](Pages/PagesSetup.cs) connects those props to the React pages in
[ClientApp/pages](ClientApp/pages/) and generates TypeScript definitions under [types](types/).
Change the server definitions when the page contract changes.

[app.html](app.html) loads [ClientApp/app.tsx](ClientApp/app.tsx). Vite writes the production
manifest and assets into `wwwroot/build/`. During development the server finds Vite via `wwwroot/hot`.
Till requests enter through [Registers](Registers/). Business rules live in the shared libraries.

## Run locally

Start [PostgreSQL and the demo shop](../../../README.md#develop). From this directory run
`bun install --frozen-lockfile` and `bun run build`, then `dotnet run -- --urls http://127.0.0.1:5180`.
For live edits, run `bun run dev` in a second terminal and visit the ASP.NET Core URL.
Stop the Vite dev server before testing production assets.

Run `bun run check` for the client and `dotnet build` for the host.
[HTTP and browser tests](../../../tests/apps/aster) run through the [shared test runner](../../../tests/README.md).
