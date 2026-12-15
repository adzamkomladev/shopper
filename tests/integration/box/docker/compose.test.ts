import { execFileSync } from "node:child_process";
import { appendFileSync, cpSync, mkdtempSync, readFileSync, rmSync, statSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { expect, test } from "vite-plus/test";
import { buildInfo } from "@shopper/config";
import pins from "../../../../tooling/installer/pins.json";

test("the downloaded Compose files initialise once, with private credentials and durable identity", () => {
  const cwd = mkdtempSync(join(tmpdir(), "shopper-compose-"));
  try {
    cpSync("tooling/docker/box", cwd, { recursive: true });
    const init = () =>
      execFileSync("sh", ["init.sh", buildInfo.version], { cwd, encoding: "utf8" });
    expect(init()).toMatch(/Setup code: [A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}/);
    const env = () => readFileSync(join(cwd, ".env"), "utf8");
    const first = env();
    expect(statSync(join(cwd, ".env")).mode & 0o777).toBe(0o600);
    expect(init()).not.toContain("Setup code:");
    expect(env()).toBe(first);
    appendFileSync(join(cwd, ".env"), "\nSHOPPER_LICENCE_URL=https://licence.example\n");
    const config = JSON.parse(
      execFileSync("docker", ["compose", "-f", "compose.yml", "config", "--format", "json"], {
        cwd,
        encoding: "utf8",
      }),
    );
    const services = config.services;
    expect(services.postgres.image).toBe(`postgres:${pins.postgresMajor}`);
    expect(services.engine.image).toBe(pins.engineImage);
    expect(services.mdns.network_mode).toBe("host");
    expect(services.updater.network_mode).toBe("none");
    expect(services.updater.volumes).toContainEqual(
      expect.objectContaining({ target: "/var/run/docker.sock" }),
    );
    expect(services.box.volumes).not.toContainEqual(
      expect.objectContaining({ target: "/var/run/docker.sock" }),
    );
    expect(services.box.environment.SHOPPER_DOCKER).toBe("1");
    expect(services.box.environment.SHOPPER_LICENCE_URL).toBe("https://licence.example");
    expect(services.caddy.ports).toEqual(
      expect.arrayContaining([expect.objectContaining({ target: 443 })]),
    );
    expect(services.box.image).toBe(`shopper-box:${buildInfo.version}`);
    expect(services.box.volumes).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ type: "volume", target: "/var/lib/shopper" }),
      ]),
    );
    expect(services.box.environment.SHOPPER_MACHINE_ID_FILE).toBe("/var/lib/shopper/machine-id");
    const secrets = [
      services.postgres.environment.POSTGRES_PASSWORD,
      services.engine.environment.RIVET__AUTH__ADMIN_TOKEN,
      services.box.environment.SHOPPER_AUTH_SECRET,
      services.box.environment.SHOPPER_LINK_SECRET,
    ];
    expect(new Set(secrets).size).toBe(secrets.length);
    for (const secret of secrets) {
      expect(secret).toMatch(/^[a-f0-9]{40,}$/);
      expect(first).toContain(secret);
      expect(readFileSync(join(cwd, "compose.yml"), "utf8")).not.toContain(secret);
    }
    expect(services.box.environment.RIVET_TOKEN).toBe(secrets[1]);
  } finally {
    rmSync(cwd, { recursive: true, force: true });
  }
});
