import { and, eq } from "drizzle-orm";
import { defineCommand, type CommandContext } from "@shopper/audit";
import { licencePurchase, org, type ShopperDatabase } from "@shopper/db-pg";
import type { Blobs } from "@shopper/ports";
import { AssetError } from "./errors";
import { assetPolicy } from "./schemas/policy";

/** Only this build's fixed list of files can be signed. The till has its own public feed. */
export async function releaseDownloads(
  db: ShopperDatabase,
  context: CommandContext,
  blobs?: Blobs,
) {
  const version = context.appVersion;
  const files = {
    installer: `shopper-box-installer-${version}.run`,
    update: `shopper-box-update-${version}.tgz`,
    image: `shopper-box-image-${version}.tar`,
    compose: "compose.yml",
    init: "init.sh",
    env: ".env.example",
  };
  const links: Record<string, string> = {};
  for (const [name, file] of Object.entries(files))
    links[name] = (await grant(db, context, { file, blobs })).url;
  return links;
}

const grant = defineCommand({
  name: "asset.release_download.issue",
  async run(tx, context, input: { file: string; blobs?: Blobs }) {
    const [paid] = await tx
      .select({ id: licencePurchase.id })
      .from(licencePurchase)
      .innerJoin(org, eq(org.id, licencePurchase.orgId))
      .where(
        and(
          eq(org.id, context.orgId),
          eq(org.mode, "relay"),
          eq(licencePurchase.kind, "licence"),
          eq(licencePurchase.status, "paid"),
        ),
      );
    if (!paid) throw new AssetError("Buy a Box licence to download these files.", 402);
    if (!input.blobs?.createReleaseDownload)
      throw new AssetError("Release downloads are unavailable.", 503);
    const version = context.appVersion;
    const url = await input.blobs.createReleaseDownload(
      `v${version}/${input.file}`,
      assetPolicy.release_download.seconds,
    );
    return { version, url };
  },
  audit: (input, output) => ({ file: input.file, version: output.version }),
});
