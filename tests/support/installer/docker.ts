import { execFileSync, spawnSync } from "node:child_process";
import { cp, mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { tmpdir } from "node:os";
import { expect } from "vite-plus/test";
import { generateKey } from "@shopper/core/licence";
import { buildInfo } from "@shopper/config";
import { sealBox } from "../../../tooling/box/seal";
import { writeManifest } from "../../../tooling/release/sign";
import { buildBoxImage } from "../../../tooling/docker/image";

export async function dockerBox() {
  const cwd = await mkdtemp(join(tmpdir(), "shopper-docker-"));
  const compose = (...args: string[]) =>
    execFileSync("docker", ["compose", "-p", `shopper-test-${process.pid}`, ...args], {
      cwd,
      encoding: "utf8",
      stdio: ["ignore", "pipe", "pipe"],
    });
  const release = await generateKey();
  const issuer = await generateKey();
  const slot = join(cwd, "slot");
  const portal = join(cwd, "portal");
  const version = `${buildInfo.version}-test-${process.pid}`;
  const get = (path: string) =>
    execFileSync(
      "curl",
      [
        "-kfLsS",
        "--noproxy",
        "*",
        "--resolve",
        "shopper.local:19443:127.0.0.1",
        "-H",
        "accept: text/html",
        `https://shopper.local:19443${path}`,
      ],
      { encoding: "utf8" },
    );
  const destroy = async (...updates: string[]) => {
    try {
      compose("down", "-v");
    } finally {
      spawnSync(
        "docker",
        ["image", "rm", ...[version, ...updates].map((tag) => `shopper-box:${tag}`)],
        { stdio: "ignore" },
      );
      await rm(cwd, { recursive: true, force: true });
    }
  };
  await cp("tooling/docker/box", cwd, { recursive: true });
  await writeFile(
    join(cwd, "compose.override.yml"),
    `services:
  postgres: {mem_limit: 768m}
  engine: {mem_limit: 512m}
  box: {mem_limit: 1g}
  mdns:
    network_mode: bridge
    environment: {SHOPPER_INTERFACE: eth0}
    mem_limit: 64m
  updater: {mem_limit: 512m}
  caddy:
    mem_limit: 128m
    ports: !override ["127.0.0.1:19443:443"]
`,
  );
  const code = execFileSync("sh", ["init.sh", version], { cwd, encoding: "utf8" })
    .split("Setup code: ")[1]
    ?.trim();
  await mkdir(portal);
  await mkdir(slot);
  await writeFile(join(portal, "index.html"), "<!doctype html><title>Shopper</title>");
  await sealBox({
    out: join(slot, "shopper-box"),
    portal,
    env: { SHOPPER_RELEASE_KEY: release.publicKey, SHOPPER_LICENCE_ISSUER: issuer.publicKey },
  });
  await writeManifest(slot, release.privateKey, { kind: "install" });
  await buildBoxImage(slot, version).catch(async (error: unknown) => {
    await rm(cwd, { recursive: true, force: true });
    throw error;
  });
  return {
    compose,
    destroy,
    cwd,
    get,
    release,
    issuer,
    code,
    version,
    async start() {
      compose("up", "-d");
      await expect
        .poll(() => get("/api/health/ready"), { timeout: 120_000, interval: 2000 })
        .toContain("ready");
    },
  };
}
