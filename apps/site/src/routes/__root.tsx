import "../styles.css";
import { createRootRoute, HeadContent, Scripts } from "@tanstack/react-router";
import { Landing } from "../landing";

export const Route = createRootRoute({
  head: () => ({
    meta: [
      { charSet: "utf-8" },
      { name: "viewport", content: "width=device-width, initial-scale=1" },
      { title: "Shopper · Point of sale for Ghanaian supermarkets" },
    ],
  }),
  shellComponent: () => (
    <html lang="en">
      <head>
        <HeadContent />
      </head>
      <body>
        <Landing />
        <Scripts />
      </body>
    </html>
  ),
});
