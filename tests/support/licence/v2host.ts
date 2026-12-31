import { spawn } from "node:child_process";
import { once } from "node:events";
import { mkdtemp, rm } from "node:fs/promises";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { emptyDatabase } from "../migration/archive";

export async function v2LicenceHost(issuer: string) {
  const db = await emptyDatabase();
  const dir = await mkdtemp(join(tmpdir(), "v2-licence-"));
  const url = new URL(db.connectionString);
  const listener = createServer();
  listener.listen(0, "127.0.0.1");
  await once(listener, "listening");
  const port = (listener.address() as { port: number }).port;
  await new Promise<void>((resolve) => listener.close(() => resolve()));
  const base = `http://127.0.0.1:${port}`;
  const env = {
    PATH: process.env.PATH ?? "/usr/bin:/bin",
    HOME: dir,
    TMPDIR: dir,
    ASPNETCORE_ENVIRONMENT: "Production",
    ...(process.env.DOTNET_ROOT && { DOTNET_ROOT: process.env.DOTNET_ROOT }),
  };
  const host = spawn(process.env.SHOPPER_TEST_V2_BOX!, ["--urls", base], {
    stdio: ["ignore", "ignore", "pipe"],
    env: {
      ...env,
      SHOPPER_DATABASE: `Host=${url.hostname};Port=${url.port};Username=${decodeURIComponent(url.username)};Password=${decodeURIComponent(url.password)};Database=${url.pathname.slice(1)}`,
      SHOPPER_LICENCE_SIGNING_KEY: issuer,
    },
  });
  let errors = "";
  host.stderr?.on("data", (chunk: Buffer) => {
    errors += chunk.toString();
  });
  const close = async () => {
    if (host.exitCode === null) {
      host.kill();
      await once(host, "exit");
    }
    await db.close();
    await rm(dir, { recursive: true, force: true });
  };
  for (let attempt = 0; attempt < 300; attempt++) {
    if (
      await fetch(`${base}/health`).then(
        (r) => r.ok,
        () => false,
      )
    )
      return { db, dir, base, env, close };
    if (host.exitCode !== null) {
      await close();
      throw new Error(
        `v2 host exited: ${errors.replaceAll(issuer, "[redacted]").replaceAll(decodeURIComponent(url.password), "[redacted]")}`,
      );
    }
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
  await close();
  throw new Error("v2 host did not start");
}
