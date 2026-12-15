import { defineConfig } from "cf/config";

export default defineConfig(({ mode }) => {
  const stage = mode === "prod" ? "production" : mode === "staging" ? "staging" : "dev";
  return {
    accountId: "bd9ef997b398c9aeeee8ac3d3618efdc",
    worker: {
      name: `shopper-site-${stage}`,
      compatibilityDate: "2026-10-05",
      domains:
        stage === "dev" ? [] : [`shopper-site${stage === "staging" ? "-staging" : ""}.temtem.dev`],
      env: {},
    },
  };
});
