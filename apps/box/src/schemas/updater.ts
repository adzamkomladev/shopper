import * as v from "valibot";
import { updateFile } from "@shopper/core/release";

export const dockerUpdate = v.strictObject({
  file: updateFile,
  version: v.pipe(v.string(), v.regex(/^[0-9][A-Za-z0-9._-]{0,127}$/)),
});
