import "../styles.css";
import { QueryClientProvider } from "@tanstack/react-query";
import type { BackofficeContext } from "@shopper/backoffice";
import {
  createRootRouteWithContext,
  ClientOnly,
  HeadContent,
  Outlet,
  Scripts,
  useRouter,
} from "@tanstack/react-router";
import { themeScript } from "@shopper/ui/hooks/theme";
import { favicon } from "@shopper/ui/favicon";
import { HostMeta } from "../components/host/meta";

export const Route = createRootRouteWithContext<BackofficeContext>()({
  head: () => ({
    links: [favicon],
    meta: [
      { charSet: "utf-8" },
      { name: "viewport", content: "width=device-width, initial-scale=1" },
      { title: "Shopper" },
    ],
  }),
  component: Portal,
  shellComponent: Document,
});

function Portal() {
  const { queryClient } = useRouter().options.context;
  return (
    <QueryClientProvider client={queryClient}>
      <HostMeta />
      {/* The prerendered SPA shell has no signed-in or public route content. */}
      <ClientOnly>
        <Outlet />
      </ClientOnly>
    </QueryClientProvider>
  );
}

function Document({ children }: { children: React.ReactNode }) {
  return (
    // The theme script sets data-theme before React hydrates.
    <html lang="en" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeScript }} />
        <HeadContent />
      </head>
      <body>
        {children}
        <Scripts />
      </body>
    </html>
  );
}
