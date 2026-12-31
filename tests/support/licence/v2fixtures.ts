import { cp, mkdir, writeFile } from "node:fs/promises";
import { confirmLicence, generateKey, issueLicence } from "@shopper/core/licence";
import { sha256 } from "@shopper/utils";

// Generates disposable fixtures using the retained v1 signer. The output directory is local test data.
const root = process.argv[2];
if (!root) throw new Error("Pass an empty fixture directory.");
await mkdir(root);
const issuer = await generateKey();
await writeFile(`${root}/issuer.pub`, issuer.publicKey);
await writeFile(`${root}/issuer.private`, issuer.privateKey, { mode: 0o600 });
const base = `${root}/base`;
await mkdir(base, { recursive: true });
const machineId = "local11-machine";
await writeFile(`${base}/machine-id`, `${machineId}\n`);
const box = await generateKey();
await writeFile(`${base}/box.key`, box.privateKey, { mode: 0o600 });
const machine = await sha256(machineId);
const issue = (days: number) =>
  issueLicence(issuer.privateKey, {
    id: "0197a000-0000-7000-8000-0000000000c1",
    org: "0197a000-0000-7000-8000-0000000000c2",
    site: "Test shop",
    machine,
    key: box.publicKey,
    terminals: 1,
    issuedAt: new Date(Date.now() - days * 86_400_000).toISOString(),
    maintenanceUntil: "2099-01-01",
  });
for (const state of [
  "valid",
  "grace",
  "stale",
  "confirmed",
  "forged",
  "machine",
  "key",
  "malformed",
  "bad-confirmation",
]) {
  const dir = `${root}/${state}`;
  await cp(base, dir, { recursive: true });
  const licence = await issue(
    state === "grace" ? 31 : ["stale", "confirmed", "bad-confirmation"].includes(state) ? 61 : 0,
  );
  if (state === "forged") licence.site = "Changed";
  if (state === "machine") await writeFile(`${dir}/machine-id`, "another-machine\n");
  if (state === "key")
    await writeFile(`${dir}/box.key`, (await generateKey()).privateKey, { mode: 0o600 });
  await writeFile(
    `${dir}/licence.json`,
    state === "malformed"
      ? JSON.stringify(licence).replace("{", '{"format":"lic/1",')
      : JSON.stringify(licence),
  );
  if (state === "bad-confirmation") await writeFile(`${dir}/confirmation.json`, "{bad");
  if (state === "confirmed")
    await writeFile(
      `${dir}/confirmation.json`,
      JSON.stringify(await confirmLicence(issuer.privateKey, licence.id, new Date())),
    );
}
console.log(`Fixture issuer ${issuer.publicKey}; directories ${root}`);
