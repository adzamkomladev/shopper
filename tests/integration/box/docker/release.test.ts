import { execFileSync, spawnSync } from "node:child_process";
import { mkdir, mkdtemp, readFile, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { expect, test } from "vite-plus/test";
import { buildInfo } from "@shopper/config";
import { generateKey } from "@shopper/core/licence";
import { readManifest } from "@shopper/core/release";
import { sha256 } from "@shopper/utils";
import { buildInstaller } from "../../../../tooling/installer/build";

test("the release stages one loadable image and signs those same bytes inside the native update", async () => {
  const cwd = await mkdtemp(join(tmpdir(), "shopper-release-"));
  const version = `${buildInfo.version}-release-test-${process.pid}`;
  const key = await generateKey();
  const debs = join(cwd, "debs");
  const portal = join(cwd, "portal");
  const dockerDir = join(cwd, "download");
  try {
    await mkdir(debs);
    await mkdir(portal);
    await writeFile(join(portal, "index.html"), "<title>Shopper</title>");
    const update = { out: join(cwd, "update.tgz"), version, dockerDir };
    await buildInstaller({
      out: join(cwd, "install.run"),
      releaseKey: key.privateKey,
      portal,
      debs,
      update,
    });
    for (const file of ["compose.yml", "init.sh", ".env.example"]) {
      expect(await readFile(join(dockerDir, file), "utf8")).toBe(
        await readFile(join("tooling/docker/box", file), "utf8"),
      );
    }
    execFileSync("tar", ["-xzf", "update.tgz", "./manifest.json", "./image.tar"], { cwd });
    const signed = await readManifest(
      key.publicKey,
      JSON.parse(await readFile(join(cwd, "manifest.json"), "utf8")),
    );
    if (!signed.ok) throw new Error(signed.reason);
    expect(signed.manifest.version).toBe(version);
    const data = join(dockerDir, `shopper-box-image-${version}.tar`);
    execFileSync("cmp", [data, join(cwd, "image.tar")]);
    expect(signed.manifest.files["image.tar"]).toBe(await sha256(await readFile(data)));
    execFileSync("docker", ["image", "rm", `shopper-box:${version}`]);
    expect(execFileSync("docker", ["load", "-i", data], { encoding: "utf8" })).toContain(
      `shopper-box:${version}`,
    );
  } finally {
    spawnSync("docker", ["image", "rm", `shopper-box:${version}`]);
    await rm(cwd, { recursive: true, force: true });
  }
});
