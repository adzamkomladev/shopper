import { execFileSync } from "node:child_process";
import { cp, mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import pins from "../installer/pins.json" with { type: "json" };

/** Build from the signed install slot. Only the client files for this image enter the Docker context. */
export async function buildBoxImage(slot: string, version: string) {
  const cwd = await mkdtemp(join(tmpdir(), "shopper-image-"));
  try {
    await cp(fileURLToPath(new URL("./box", import.meta.url)), cwd, { recursive: true });
    await cp(
      fileURLToPath(new URL("../../apps/box/deploy/Caddyfile", import.meta.url)),
      join(cwd, "Caddyfile"),
    );
    await cp(slot, join(cwd, "slot"), { recursive: true });
    execFileSync(
      "docker",
      [
        "build",
        "--memory",
        "3g",
        "--build-arg",
        `PGDG_FINGERPRINT=${pins.pgdgKeyFingerprint}`,
        "-t",
        `shopper-box:${version}`,
        ".",
      ],
      { cwd, stdio: "inherit" },
    );
  } finally {
    await rm(cwd, { force: true, recursive: true });
  }
}
