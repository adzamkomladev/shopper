import "../styles.css";
import { createRootRoute, HeadContent, Scripts } from "@tanstack/react-router";
import { Landing } from "../landing";
import { themeScript } from "@shopper/ui/hooks/theme";
import { favicon } from "@shopper/ui/favicon";

export const Route = createRootRoute({
  head: () => ({
    links: [favicon],
    meta: [
      { charSet: "utf-8" },
      { name: "viewport", content: "width=device-width, initial-scale=1" },
      { title: "Shopper · Point of sale for Ghanaian supermarkets" },
    ],
  }),
  shellComponent: () => (
    <html lang="en" suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeScript }} />
        <HeadContent />
      </head>
      <body>
        <Landing />
        <Scripts />
      </body>
    </html>
  ),
});
