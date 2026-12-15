import { execFile } from "node:child_process";
import { mkdir, readdir, readFile, rm } from "node:fs/promises";
import { join } from "node:path";
import { promisify } from "node:util";
import { BoxUpdateError } from "@shopper/api";
import { changedFiles, type Manifest } from "@shopper/core/release";

const run = promisify(execFile);

export async function stageSlot(dir: string, path: string, manifest: Manifest) {
  await emptySlot(dir);
  await run("tar", ["-xzf", path, "-C", dir]);
  const changed = await changedFiles(manifest, (name) =>
    readFile(join(dir, name)).catch(() => undefined),
  );
  if (changed.length) {
    await emptySlot(dir);
    throw new BoxUpdateError(422, `${changed.join(", ")} is not what Shopper signed.`);
  }
}

// The slot's folder belongs to the box's user but its parent does not, so it is emptied, never removed.
async function emptySlot(dir: string) {
  await mkdir(dir, { recursive: true });
  for (const name of await readdir(dir))
    await rm(join(dir, name), { recursive: true, force: true });
}
