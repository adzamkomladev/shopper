import { readFile, writeFile } from "node:fs/promises";
import { confirmLicence, issueLicence } from "@shopper/core/licence";

const [privateKeyFile, requestFile, output] = process.argv.slice(2);
if (!privateKeyFile || !requestFile || !output)
  throw new Error("Pass issuer key, request and output directory.");
const issuer = await readFile(privateKeyFile, "utf8");
const request = JSON.parse(
  Buffer.from((await readFile(requestFile, "utf8")).trim(), "base64url").toString(),
);
const fields = {
  id: "0197a000-0000-7000-8000-0000000000c1",
  org: "0197a000-0000-7000-8000-0000000000c2",
  site: "Test shop",
  machine: request.machine,
  key: request.key,
  terminals: 1,
  issuedAt: new Date(Date.now() - 61 * 86_400_000).toISOString(),
  maintenanceUntil: "2099-01-01",
};
const licence = await issueLicence(issuer, fields);
await writeFile(`${output}/valid.json`, JSON.stringify(licence));
await writeFile(
  `${output}/machine.json`,
  JSON.stringify(await issueLicence(issuer, { ...fields, machine: "a".repeat(64) })),
);
await writeFile(`${output}/forged.json`, JSON.stringify({ ...licence, site: "Changed" }));
const confirmation = await confirmLicence(issuer, licence.id, new Date());
await writeFile(`${output}/incoming-confirmation.json`, JSON.stringify(confirmation));
await writeFile(
  `${output}/older-confirmation.json`,
  JSON.stringify(await confirmLicence(issuer, licence.id, new Date(Date.now() - 86_400_000))),
);
await writeFile(
  `${output}/forged-confirmation.json`,
  JSON.stringify({ ...confirmation, licence: "0197a000-0000-7000-8000-0000000000c3" }),
);
