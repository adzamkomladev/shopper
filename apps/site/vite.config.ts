import { defineConfig } from "vite-plus";
import { cloudflare } from "@cloudflare/vite-plugin";
import { tanstackStart } from "@tanstack/react-start/plugin/vite";
import react, { reactCompilerPreset } from "@vitejs/plugin-react";
import babel from "@rolldown/plugin-babel";
import tailwindcss from "@tailwindcss/vite";
import { buildDefines, buildTask, productionBuild } from "../../tooling/build/info";

export default defineConfig(({ command }) => ({
  run: { tasks: { build: buildTask("vp build") } },
  plugins: [
    productionBuild(),
    // Start prerenders through its Node preview; only the client output goes to Static Assets.
    command === "build" && cloudflare(),
    tanstackStart({ spa: { enabled: true, prerender: { outputPath: "/index" } } }),
    tailwindcss(),
    react(),
    babel({ presets: [reactCompilerPreset()] }),
  ],
  define: buildDefines,
  ssr: command === "build" ? { noExternal: true } : {},
  server: { port: 5176 },
}));
