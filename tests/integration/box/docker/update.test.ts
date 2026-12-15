import { execFileSync } from "node:child_process";
import { appendFile, mkdir } from "node:fs/promises";
import { join } from "node:path";
import { v7 } from "uuid";
import { expect, test } from "vite-plus/test";
import { licenceFromRequest } from "@shopper/core/licence";
import { dockerBox } from "../../../support/installer/docker";
import { buildUpdate } from "../../../../tooling/installer/update";
import { sealBox } from "../../../../tooling/box/seal";
import { writeManifest } from "../../../../tooling/release/sign";
import { buildBoxImage } from "../../../../tooling/docker/image";

test("the socket sidecar refuses forged bundles, applies a signed image and rolls back a failed doctor", async () => {
  const site = await dockerBox();
  const dir = "/var/lib/shopper/updates";
  const good = `9.9.${process.pid}`;
  const bad = `9.10.${process.pid}`;
  const image = () => site.compose("images", "--format", "json", "box");
  const result = async (status: string, version: string) => {
    await expect
      .poll(() => site.compose("exec", "-T", "updater", "cat", `${dir}/result.json`), {
        timeout: 300_000,
        interval: 2000,
      })
      .toContain(`"status":"${status}"`);
    const last = JSON.parse(site.compose("exec", "-T", "updater", "cat", `${dir}/result.json`));
    expect(last.version).toBe(version);
    return last.message;
  };
  const wizard = (path: string, data: unknown) =>
    execFileSync(
      "curl",
      [
        "-kfsS",
        "--noproxy",
        "*",
        "--resolve",
        "shopper.local:19443:127.0.0.1",
        "-c",
        "cookies",
        "-b",
        "cookies",
        "-H",
        "origin: https://shopper.local",
        "-H",
        "content-type: application/json",
        "-d",
        JSON.stringify(data),
        `https://shopper.local:19443/api${path}`,
      ],
      { cwd: site.cwd, encoding: "utf8" },
    );
  const credentials = { email: "esi@example.com", password: "a long enough passphrase" };
  try {
    const key = execFileSync(
      "docker",
      [
        "run",
        "--rm",
        `shopper-box:${site.version}`,
        "sh",
        "-c",
        "age-keygen 2>/dev/null | age-keygen -y",
      ],
      { encoding: "utf8" },
    ).trim();
    await appendFile(
      join(site.cwd, ".env"),
      `\nSHOPPER_BACKUP_RECIPIENT=${key}\nSHOPPER_BACKUP_REMOTE=/var/lib/shopper/remote\n`,
    );
    await site.start();
    expect(site.compose("ps", "--services", "--status", "running")).toContain("updater");
    const licence = await licenceFromRequest(
      site.issuer.privateKey,
      JSON.parse(site.get("/api/install")).licence.request,
      {
        id: v7(),
        org: v7(),
        site: "Osu",
        terminals: 5,
        issuedAt: new Date().toISOString(),
        maintenanceUntil: "2099-01-01",
      },
    );
    wizard("/install", {
      code: site.code,
      shop: { name: "Esi Mart", code: "esi-mart" },
      store: { name: "Osu" },
      owner: { name: "Esi Mensah", ...credentials },
      licence,
    });
    site.compose(
      "exec",
      "-T",
      "box",
      "sh",
      "-c",
      `echo invalid >${dir}/fake.tgz && echo '{"file":"fake.tgz","version":"${good}"}' >${dir}/apply.json`,
    );
    expect(await result("failed", good)).toMatch(/signature|signed/i);
    expect(image()).toContain(site.version);
    for (const version of [good, bad]) {
      const slot = join(site.cwd, version);
      await mkdir(slot);
      const tag = `shopper-box:${version}`;
      if (version === good) {
        await sealBox({
          out: join(slot, "shopper-box"),
          portal: join(site.cwd, "portal"),
          env: {
            SHOPPER_RELEASE_KEY: site.release.publicKey,
            SHOPPER_LICENCE_ISSUER: site.issuer.publicKey,
            SHOPPER_TEST_BOX_VERSION: version,
          },
        });
        await writeManifest(slot, site.release.privateKey, { kind: "install", version });
        await buildBoxImage(slot, version);
      } else
        execFileSync("docker", ["build", "--memory", "3g", "-t", tag, "-"], {
          input: `FROM shopper-box:${site.version}
USER root
RUN printf '#!/bin/sh\\nif [ "$1" = doctor ]; then exit 1; fi\\nexec /opt/shopper/current/shopper-box "$@"\\n' >/usr/local/bin/shopper-box && chmod +x /usr/local/bin/shopper-box
USER shopper
ENV PATH="/usr/local/bin:$PATH"
`,
        });
      execFileSync("docker", ["save", "-o", join(slot, "image.tar"), tag]);
      execFileSync("docker", ["image", "rm", tag]);
      const file = `update-${version}.tgz`;
      await buildUpdate({
        slot,
        out: join(site.cwd, file),
        releaseKey: site.release.privateKey,
        version,
      });
      site.compose("cp", file, `box:${dir}/${file}`);
      wizard("/auth/sign-in/email", credentials);
      expect(wizard("/updates/install", { file })).toContain("started");
      const message = await result(version === good ? "applied" : "rolled_back", version);
      if (version === bad) expect(message).toContain("doctor");
      expect(image()).toContain(good);
      expect(
        site
          .compose("exec", "-T", "box", "curl", "-fsSi", "http://127.0.0.1:3001/api/health")
          .toLowerCase(),
      ).toContain(`shopper-version: ${good}`);
      expect(site.get("/api/health/ready")).toContain("ready");
    }
    expect(site.compose("exec", "-T", "box", "ls", "remote")).toContain(".dump.age");
  } finally {
    await site.destroy(good, bad);
  }
});
