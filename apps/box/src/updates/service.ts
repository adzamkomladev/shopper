import { mkdir, readdir, readFile, realpath, rename, rm, writeFile } from "node:fs/promises";
import { basename, join } from "node:path";
import * as v from "valibot";
import { BoxUpdateError, type BoxUpdates } from "@shopper/api";
import {
  boxUpdateId,
  boxUpdateParams,
  recordUpdate,
  runBoxUpdate,
  scheduleUpdate,
  updateCheckpoint,
  updateFile,
  type BoxUpdateDeps,
} from "@shopper/core/release";
import type { Launch } from "@shopper/adapters-box";
import { readBundle } from "./bundle";
import { applyTaxPackBundle } from "./taxpack";
import { stageSlot } from "./slot";

/**
 * The box's update bundles: those in `SHOPPER_UPDATES_DIR` (put there by USB or scp, never uploaded through the
 * browser), verified against Shopper's release key and the licence's maintenance date. Docker delegates backup
 * and image switching to its updater; native installs stage a spare slot for shopper-apply.
 */
export function boxUpdates(options: {
  env: Record<string, string | undefined>;
  releaseKey: string;
  installed: { version: string; schemaVersion: number };
  maintenanceUntil: () => Promise<string | undefined>;
  /** A verified backup (Day 37); rejects when backups are not set up, which refuses the update. */
  backup: () => Promise<void>;
  withDatabase: BoxUpdateDeps["withDatabase"];
  launch: Launch;
}): BoxUpdates {
  const updates = options.env.SHOPPER_UPDATES_DIR ?? ".shopper/updates";
  const root = options.env.SHOPPER_SLOTS_DIR ?? "/opt/shopper";
  const docker = options.env.SHOPPER_DOCKER === "1";
  const state = (name: string) => join(updates, name);
  const readState = async (name: string): Promise<Record<string, string> | undefined> =>
    readFile(state(name), "utf8").then(
      (text) => JSON.parse(text) as Record<string, string>,
      () => undefined,
    );

  const slot = async () =>
    basename(await realpath(join(root, "current")).catch(() => join(root, "slots", "a"))) === "b"
      ? "b"
      : "a";

  async function prepare(file: string, kinds: string[] = ["update"]) {
    const name = v.safeParse(updateFile, file);
    if (!name.success) throw new BoxUpdateError(400, "That is not an update bundle's file name.");
    const bundle = await readBundle(join(updates, name.output), {
      releaseKey: options.releaseKey,
      installed: options.installed,
      maintenanceUntil: await options.maintenanceUntil(),
    }).catch(() => undefined);
    if (!bundle) throw new BoxUpdateError(404, "That bundle is not in the updates folder.");
    if (!bundle.ok) throw new BoxUpdateError(422, bundle.message);
    if (!bundle.verdict.ok) throw new BoxUpdateError(422, bundle.verdict.message);
    if (!kinds.includes(bundle.manifest.kind))
      throw new BoxUpdateError(
        422,
        "A tax rule pack is applied at once, never into a slot or later.",
      );
    return { path: join(updates, name.output), manifest: bundle.manifest };
  }

  // One update at a time, from the first step: two requests must not unpack into the same spare slot. Held from the
  // start of `stage` until `handoff` has written the request (which then guards by itself) or a step fails.
  let reserved = false;
  const spareSlot = async () => ((await slot()) === "a" ? "b" : "a");

  // Backup first, then unpack into the spare slot and check every file against the signed manifest. Any refusal leaves
  // the running slot, and the spare, as they were. The root helper is asked to switch only by `handoff`.
  async function stage(file: string) {
    if (reserved) throw new BoxUpdateError(409, "An update is already being installed.");
    reserved = true;
    try {
      if (await readState("apply.json"))
        throw new BoxUpdateError(409, "An update is already being installed.");
      return await unpack(file);
    } catch (error) {
      reserved = false;
      throw error;
    }
  }

  async function unpack(file: string) {
    const { path, manifest } = await prepare(file);
    if (docker) {
      if (!manifest.files["image.tar"])
        throw new BoxUpdateError(422, "This update has no Docker image.");
      return manifest.version;
    }
    await options.backup().catch((error: unknown) => {
      throw new BoxUpdateError(
        409,
        `The update needs a verified backup first, and it failed: ${error instanceof Error ? error.message : String(error)}`,
      );
    });
    await stageSlot(join(root, "slots", await spareSlot()), path, manifest);
    return manifest.version;
  }

  async function handoff(file: string, version: string) {
    try {
      await mkdir(updates, { recursive: true });
      await rm(state("result.json"), { force: true });
      const request = { slot: docker ? undefined : await spareSlot(), version, file };
      await writeFile(state("apply.tmp"), JSON.stringify(request));
      await rename(state("apply.tmp"), state("apply.json"));
    } finally {
      reserved = false;
    }
  }

  const deps: BoxUpdateDeps = {
    withDatabase: options.withDatabase,
    appVersion: options.installed.version,
    async apply(file, instanceId) {
      // Cancelled or replaced since it was scheduled: another schedule owns the folder's state now.
      if ((await readState("scheduled.json"))?.instanceId !== instanceId) return undefined;
      const version = await stage(file);
      await rm(state("scheduled.json"), { force: true });
      return { version };
    },
    handoff,
  };
  const launcher = options.launch("box-update", boxUpdateParams, (flow, params) =>
    runBoxUpdate(flow, deps, params),
  );

  return {
    async overview() {
      const names = await readdir(updates).catch(() => []);
      const context = {
        releaseKey: options.releaseKey,
        installed: options.installed,
        maintenanceUntil: await options.maintenanceUntil(),
      };
      const found = await Promise.all(
        names
          .filter((name) => v.is(updateFile, name))
          .map(async (file) => ({
            file,
            bundle: await readBundle(join(updates, file), context).catch(() => undefined),
          })),
      );
      const scheduled = await readState("scheduled.json");
      const last = await readState("result.json");
      return {
        running: { version: options.installed.version, slot: await slot() },
        bundles: found
          .flatMap(({ file, bundle }) =>
            bundle?.ok
              ? [
                  {
                    file,
                    kind: bundle.manifest.kind,
                    version: bundle.manifest.version,
                    builtAt: bundle.manifest.builtAt,
                    verdict: bundle.verdict,
                  },
                ]
              : [],
          )
          .sort((a, b) => b.builtAt.localeCompare(a.builtAt)),
        ...(last ? { last: last as never } : {}),
        ...(scheduled && Date.parse(scheduled.at!) > Date.now()
          ? { scheduled: { file: scheduled.file!, at: scheduled.at! } }
          : {}),
      };
    },
    async install(file, who) {
      const { path, manifest } = await prepare(file, ["update", "taxpack"]);
      if (manifest.kind === "taxpack") {
        const deps = { withDatabase: options.withDatabase, appVersion: options.installed.version };
        return { kind: "taxpack", applied: await applyTaxPackBundle(path, manifest, deps, who) };
      }
      const version = await stage(file);
      // The audit entry commits before the handoff: the helper restarts this process.
      await options
        .withDatabase((db) =>
          recordUpdate(
            db,
            { ...who, appVersion: options.installed.version },
            { file, status: "started", version },
          ),
        )
        .catch(async (error: unknown) => {
          reserved = false;
          throw error;
        });
      await handoff(file, version);
      return { kind: "update" };
    },
    async schedule(file, at, who) {
      await prepare(file);
      if (Date.parse(at) <= Date.now())
        throw new BoxUpdateError(422, "Pick a time that has not passed.");
      const instanceId = boxUpdateId(who.orgId, at);
      await mkdir(updates, { recursive: true });
      await writeFile(state("scheduled.json"), JSON.stringify({ instanceId, file, at }));
      await options
        .withDatabase((db) =>
          scheduleUpdate(
            db,
            { orgId: who.orgId, actorId: who.actorId, appVersion: options.installed.version },
            { instanceId, file, at, launch: (id, params) => launcher.start(id, params) },
            updateCheckpoint(instanceId, "schedule", "waiting"),
          ),
        )
        .catch(async (error: unknown) => {
          await rm(state("scheduled.json"), { force: true });
          throw error;
        });
    },
    async cancel(who) {
      const scheduled = await readState("scheduled.json");
      await rm(state("scheduled.json"), { force: true });
      if (scheduled?.file)
        await options.withDatabase((db) =>
          recordUpdate(
            db,
            { ...who, appVersion: options.installed.version },
            { file: scheduled.file!, status: "cancelled" },
          ),
        );
    },
  };
}
