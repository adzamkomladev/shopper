import { readFile } from "node:fs/promises";
import { verifyArchive } from "@shopper/export/verify";

const result = await verifyArchive(await readFile(process.argv[2]!));
if (!result.ok) throw new Error(JSON.stringify(result));
