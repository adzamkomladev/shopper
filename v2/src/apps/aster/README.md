# Aster

Renders the browser checkout, back office and public pages.

Start at `src/app.tsx` and follow each Inertia page into `src/pages/`. Iris generates the route and page types in `types/`. Change the corresponding server definitions when a page contract changes.

Run `bun install --frozen-lockfile`, then `bun run check` here. With Iris running, use `bun run dev` for live edits. Stop it before running `bun run build`, which writes assets and the manifest to `../iris/wwwroot/build/`.

[Integration tests](../../../tests/apps/aster) · [Setup and test commands](../../../README.md#develop)
