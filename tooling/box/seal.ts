import { execFileSync } from "node:child_process";
import { copyFile, mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { packFolders } from "../../apps/box/src/pack";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "../..");

/**
 * Seals the box: the bundled entry (`src/main.ts`), the database migrations and the portal's static files compiled
 * into one Bun executable with bytecode. `vp run box:seal [--portal <dir>] [--out <file>]`.
 */
export async function sealBox(options: {
  portal: string;
  out: string;
  /** Build defines for this binary, such as `SHOPPER_RELEASE_KEY`. */
  env?: Record<string, string>;
}) {
  // The stage sits inside apps/box so the bundle's bare imports (satori, resvg) resolve from its node_modules.
  // Its own folder per run: test files seal in parallel.
  await mkdir(join(root, "apps/box/dist"), { recursive: true });
  const stage = await mkdtemp(join(root, "apps/box/dist/seal-"));
  execFileSync("node", [join(root, "tooling/build/server.mjs"), "box-sealed"], {
    cwd: join(root, "apps/box"),
    stdio: "inherit",
    env: { ...process.env, ...options.env, SHOPPER_BUILD_OUT_DIR: stage },
  });
  // Wasm the box's libraries would otherwise read from node_modules on the build machine.
  const require = createRequire(join(root, "apps/box/package.json"));
  await mkdir(join(stage, "wasm"));
  await copyFile(
    require.resolve("@resvg/resvg-wasm/index_bg.wasm"),
    join(stage, "wasm", "index_bg.wasm"),
  );
  await copyFile(
    createRequire(require.resolve("satori")).resolve("harfbuzzjs/hb.wasm"),
    join(stage, "wasm", "hb.wasm"),
  );
  await writeFile(
    join(stage, "payload.bin"),
    await packFolders({
      migrations: join(root, "packages/db/pg/migrations"),
      portal: options.portal,
      wasm: join(stage, "wasm"),
    }),
  );
  await mkdir(dirname(options.out), { recursive: true });
  // payload.bin keeps its name so the binary finds it among Bun.embeddedFiles.
  execFileSync(
    "bun",
    [
      "build",
      "--compile",
      "--bytecode",
      // The bundle is an ES module: Bun's default (CommonJS) bytecode cannot take it since Vite+ 1.10.
      "--format=esm",
      "--asset-naming=[name].[ext]",
      "./main.js",
      "./payload.bin",
      "--outfile",
      resolve(options.out),
    ],
    { cwd: stage, stdio: "inherit" },
  );
  await rm(stage, { recursive: true, force: true });
}

if (import.meta.main) {
  // indexOf is -1 for a missing flag, and argv[0] is the runtime: read only a flag that was passed.
  const flag = (name: string) => {
    if (!process.argv.includes(name)) return undefined;
    const value = process.argv[process.argv.indexOf(name) + 1];
    if (!value || value.startsWith("--")) throw new Error(`${name} needs a path`);
    return value;
  };
  await sealBox({
    portal: resolve(
      flag("--portal") ?? join(root, "apps/portal/.cloudflare/output/v0/workers/default/assets"),
    ),
    out: resolve(flag("--out") ?? join(root, "apps/box/dist/shopper-box")),
  });
}
