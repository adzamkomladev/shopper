# Shopper browser UI

The browser apps share Tailwind tokens, form controls, keyboard shortcuts, formatting and the
stored receipt renderer. Their pages, routes and generated Inertia types belong to each app.

Each app declares this package as a local Bun dependency. Run `bun install --frozen-lockfile` in
the app before using its Vite commands and again after editing this package. Docker builds copy this
directory before installing dependencies.
