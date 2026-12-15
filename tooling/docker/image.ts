import { execFileSync } from "node:child_process";
import { cp, mkdir, mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import pins from "../installer/pins.json" with { type: "json" };

/** Export exactly the same bytes for the standalone download and the signed update. */
export async function stageDockerRelease(slot: string, version: string, directory: string) {
  await buildBoxImage(slot, version);
  await mkdir(directory, { recursive: true });
  const image = join(directory, `shopper-box-image-${version}.tar`);
  execFileSync("docker", ["save", "-o", image, `shopper-box:${version}`]);
  for (const name of ["compose.yml", ".env.example", "init.sh"])
    await cp(fileURLToPath(new URL(`./box/${name}`, import.meta.url)), join(directory, name));
  return image;
}

/** Build from the signed install slot. Only files needed by this image enter the Docker context. */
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
