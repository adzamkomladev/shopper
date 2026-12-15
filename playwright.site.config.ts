import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: "tests/e2e/site",
  workers: 1,
  timeout: 90_000,
  use: { baseURL: "http://127.0.0.1:5190" },
  webServer: {
    command:
      "vp -C apps/site build --mode staging && python3 -m http.server 5190 --bind 127.0.0.1 --directory apps/site/.cloudflare/output/v0/workers/default/assets",
    port: 5190,
    timeout: 120_000,
  },
});
