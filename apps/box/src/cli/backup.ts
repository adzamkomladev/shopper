import { backupBox } from "../backup";
import { preUpdateDump } from "../updates/box";

/** `shopper-box backup`: one verified backup, run by the systemd timer (deploy/systemd/backup.service). */
export async function runBackup(env: Record<string, string | undefined>) {
  if (!env.DATABASE_URL || !env.SHOPPER_BACKUP_RECIPIENT || !env.SHOPPER_BACKUP_REMOTE)
    throw new Error(
      "DATABASE_URL, SHOPPER_BACKUP_RECIPIENT and SHOPPER_BACKUP_REMOTE are required",
    );
  const report = await backupBox({
    databaseUrl: env.DATABASE_URL,
    recipient: env.SHOPPER_BACKUP_RECIPIENT,
    remote: env.SHOPPER_BACKUP_REMOTE,
    workDir: env.SHOPPER_BACKUP_DIR ?? ".shopper/backups",
    keep: process.argv[3] === "--before-update" ? preUpdateDump(env) : undefined,
  });
  console.log(
    JSON.stringify({
      event: "backup.uploaded",
      file: report.file,
      tables: Object.keys(report.counts).length,
    }),
  );
}
