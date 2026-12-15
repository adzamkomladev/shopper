import { execFileSync } from "node:child_process";
import { existsSync, watch } from "node:fs";
import { mkdtemp, open, readFile, rename, rm, writeFile } from "node:fs/promises";
import { setTimeout as delay } from "node:timers/promises";
import * as v from "valibot";
import { buildInfo } from "@shopper/config";
import { boxLicence } from "../licence";
import { dockerUpdate } from "../schemas/updater";
import { readBundle } from "../updates/bundle";

const updates = "/var/lib/shopper/updates";
const request = `${updates}/apply.json`;
const config = "/config/.env";
const docker = (...args: string[]) =>
  execFileSync("docker", args, { cwd: "/config", encoding: "utf8", stdio: "pipe" });
const compose = (...args: string[]) => docker("compose", ...args);

/** Socket access is host root. No HTTP server; never extract a bundle into a privileged directory. */
export function runUpdater() {
  let busy = false;
  const check = async () => {
    if (busy || !existsSync(request)) return;
    busy = true;
    const result = await apply();
    await writeFile(
      `${updates}/result.tmp`,
      JSON.stringify({ ...result, at: new Date().toISOString() }),
      { flag: "wx" },
    );
    await rename(`${updates}/result.tmp`, `${updates}/result.json`);
    await rm(request);
    busy = false;
  };
  watch(updates, (_event, name) => {
    if (name === "apply.json") void check();
  });
  return check();
}

async function apply() {
  let version = "unknown";
  let failure = "Could not read the Docker update request.";
  const work = await mkdtemp("/tmp/upgrade-");
  try {
    const input = v.parse(dockerUpdate, JSON.parse(await readFile(request, "utf8")));
    version = input.version;
    const env = await readFile(config, "utf8");
    const old = env.match(/^SHOPPER_VERSION=(.+)$/m)?.[1];
    if (!old) throw new Error("Cannot determine the installed version.");
    const image = `${work}/image.tar`;
    failure = "Could not check the signed image. Copy the update again.";
    await verifyImage(`${updates}/${input.file}`, image, version, old);
    failure = "The verified backup failed. Check your backup settings.";
    compose("exec", "-T", "box", "shopper-box", "backup", "--before-update");
    failure = "Docker could not load the signed image. Check free disk space.";
    docker("load", "-i", image);
    docker("image", "inspect", `shopper-box:${version}`, "--format", "{{.Id}}");
    try {
      await writeFile(config, env.replace(/^SHOPPER_VERSION=.+$/m, `SHOPPER_VERSION=${version}`));
      compose("up", "-d", "--no-deps", "--force-recreate", "box");
      await healthy();
    } catch {
      failure =
        "The update and automatic rollback failed. Keep the pre-update backup and contact support.";
      await writeFile(config, env);
      compose("stop", "box");
      const restored = compose("run", "--rm", "--no-deps", "-T", "box", "shopper-box", "rollback");
      compose("up", "-d", "--no-deps", "--force-recreate", "box");
      await healthy();
      return {
        status: "rolled_back",
        version,
        message: `${version} failed startup or doctor. Back on ${old}. ${restored.trim()}`,
      };
    }
    failure = "The update started, but the old backup could not be removed.";
    for (const file of ["pre-update.dump", "pre-update.dump.json"])
      await rm(`${updates}/${file}`, { force: true });
    return { status: "applied", version, message: `Now running ${version} in Docker.` };
  } catch (error) {
    // Docker and pg_dump diagnostics can include connection details. Only fixed messages reach Billing.
    return {
      status: "failed",
      version,
      message: error instanceof UpdateRefused ? error.message : failure,
    };
  } finally {
    await rm(work, { recursive: true, force: true });
  }
}

class UpdateRefused extends Error {}

async function verifyImage(path: string, image: string, version: string, old: string) {
  const licence = boxLicence(process.env, { issuer: buildInfo.licenceIssuer });
  const bundle = await readBundle(path, {
    releaseKey: buildInfo.releaseKey,
    installed: { version: old, schemaVersion: buildInfo.schemaVersion },
    maintenanceUntil: (await licence?.status())?.licence?.maintenanceUntil,
  });
  if (
    !bundle.ok ||
    bundle.manifest.kind !== "update" ||
    bundle.manifest.version !== version ||
    !bundle.manifest.files["image.tar"]
  )
    throw new UpdateRefused("No matching signed Docker update.");
  if (!bundle.verdict.ok) throw new UpdateRefused(bundle.verdict.message);
  // Stream to a private file, then hash and load those exact bytes, never the USB source.
  const file = await open(image, "wx", 0o600);
  try {
    execFileSync("tar", ["-xzOf", path, "./image.tar"], { stdio: ["ignore", file.fd, "pipe"] });
  } finally {
    await file.close();
  }
  if (
    execFileSync("sha256sum", [image], { encoding: "utf8" }).split(" ")[0] !==
    bundle.manifest.files["image.tar"]
  )
    throw new UpdateRefused("The image is not what Shopper signed.");
}

async function healthy() {
  const deadline = Date.now() + 90_000;
  while (Date.now() < deadline) {
    try {
      execFileSync(
        "docker",
        [
          "compose",
          "exec",
          "-T",
          "box",
          "sh",
          "-c",
          "curl -fsS --max-time 2 http://127.0.0.1:3001/api/health/ready && exec shopper-box doctor",
        ],
        {
          cwd: "/config",
          timeout: Math.max(1, deadline - Date.now()),
          stdio: "pipe",
        },
      );
      return;
    } catch {
      await delay(1000);
    }
  }
  throw new Error("doctor timed out");
}
