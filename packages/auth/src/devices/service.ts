import type { DevicePrincipal } from "./types";
export type { DevicePrincipal } from "./types";
import * as v from "valibot";
import { and, eq, isNull, gt } from "drizzle-orm";
import { defineCommand, type CommandContext } from "@shopper/audit";
import {
  device,
  branch,
  role,
  member,
  deviceCredential,
  cashierSession,
  type ShopperDatabase,
} from "@shopper/db-pg";
import type { Cache } from "@shopper/ports";

import { loginCommand } from "./login";
import { registerUnlock } from "./unlock";
import { hashPin } from "./pin";
import { resolveUploadPrincipal } from "./upload";
import { relocateDevice } from "./relocate";
import { DeviceError, assign, consume, digest, issue } from "./commands";
import {
  cashierLoginInput,
  cashierUnlockInput,
  enrollmentInput,
  enrollmentIssueInput,
  pinInput,
  revokeDeviceInput,
} from "../schemas/devices";

export { DeviceError } from "./commands";

const revokeCommand = defineCommand({
  name: "device.revoke",
  async run(tx, c, input: { deviceId: string }) {
    const [row] = await tx
      .update(deviceCredential)
      .set({ revokedAt: new Date() })
      .where(
        and(eq(deviceCredential.orgId, c.orgId), eq(deviceCredential.deviceId, input.deviceId)),
      )
      .returning();
    if (!row) throw new DeviceError("Device not found", 404);
    await tx
      .update(cashierSession)
      .set({ revokedAt: new Date() })
      .where(and(eq(cashierSession.orgId, c.orgId), eq(cashierSession.deviceId, input.deviceId)));
    return { deviceId: input.deviceId };
  },
  audit: (input) => ({ deviceId: input.deviceId }),
});

export function createDeviceService(
  db: ShopperDatabase,
  cache: Cache,
  appVersion: string,
  orgId?: string,
) {
  const ctx = (p: DevicePrincipal): CommandContext => ({
    orgId: p.orgId,
    actorId: p.userId,
    role: p.roleName,
    deviceId: p.deviceId,
    branchId: p.branchId,
    appVersion,
  });
  const credential = async (deviceId: string, token: string) => {
    const [row] = await db
      .select({ device })
      .from(deviceCredential)
      .innerJoin(
        device,
        and(eq(device.id, deviceCredential.deviceId), eq(device.orgId, deviceCredential.orgId)),
      )
      .where(
        and(
          eq(deviceCredential.deviceId, deviceId),
          eq(deviceCredential.tokenHash, await digest(token)),
          isNull(deviceCredential.revokedAt),
        ),
      );
    if (!row) throw new DeviceError("Invalid device credential");
    return row.device;
  };
  return {
    resolveUploadPrincipal: (request: Request) => resolveUploadPrincipal(db, request, orgId),
    async list(p: DevicePrincipal) {
      const rows = await db
        .select({
          id: device.id,
          name: device.name,
          branchId: device.branchId,
          branchName: branch.name,
          createdAt: device.createdAt,
          revokedAt: deviceCredential.revokedAt,
        })
        .from(device)
        .innerJoin(branch, and(eq(branch.orgId, device.orgId), eq(branch.id, device.branchId)))
        .innerJoin(
          deviceCredential,
          and(eq(deviceCredential.orgId, device.orgId), eq(deviceCredential.deviceId, device.id)),
        )
        .where(eq(device.orgId, p.orgId));
      return rows.map((row) => ({
        ...row,
        status: row.revokedAt ? ("revoked" as const) : ("active" as const),
      }));
    },
    issueEnrollment: (p: DevicePrincipal, input: unknown) =>
      issue(db, ctx(p), v.parse(enrollmentIssueInput, input)),
    relocate: (input: unknown) => relocateDevice(db, appVersion, input),
    async enroll(input: unknown, terminalLimit?: number) {
      const data = v.parse(enrollmentInput, input);
      data.orgId = data.orgId.toLowerCase();
      if (orgId && data.orgId !== orgId.toLowerCase()) throw new DeviceError("Invalid enrollment");
      const result = await consume(
        db,
        { orgId: data.orgId, appVersion },
        { ...data, terminalLimit },
      );
      if ("error" in result) throw new DeviceError(result.error!, result.status!);
      return result;
    },
    async assignPin(p: DevicePrincipal, input: unknown) {
      const data = v.parse(pinInput, input);
      return assign(db, ctx(p), { userId: data.userId, pinHash: await hashPin(data.pin) });
    },
    async login(input: unknown) {
      const data = v.parse(cashierLoginInput, input);
      const d = await credential(data.deviceId, data.deviceToken);
      if (orgId && d.orgId !== orgId.toLowerCase())
        throw new DeviceError("Invalid device credential");
      let scope: ReturnType<Cache["request"]> | undefined;
      try {
        scope = cache.request();
      } catch {
        // PostgreSQL remains authoritative when the optional cache is unavailable.
      }
      const result = await loginCommand(
        db,
        { orgId: d.orgId, deviceId: d.id, branchId: d.branchId, appVersion },
        data,
      );
      if (scope && "userId" in data && "attempts" in result) {
        try {
          await scope.put(
            d.orgId,
            `pin/${data.userId}`,
            {
              attempts: "attempts" in result ? (result.attempts ?? 0) : 0,
              lockedUntil: "lockedUntil" in result ? (result.lockedUntil ?? null) : null,
            },
            15 * 60000,
          );
        } catch {
          // Never discard committed session credentials because their cache mirror failed.
        }
      }
      if ("error" in result)
        throw new DeviceError(
          result.error!,
          result.status!,
          result.status === 429 ? result.lockedUntil : undefined,
        );
      return {
        id: result.id!,
        token: result.token!,
        grant: result.grant!,
        issuedAt: result.issuedAt!,
        expiresAt: result.expiresAt!,
        permissions: result.permissions!,
        roleName: result.roleName!,
        userId: result.userId!,
        userName: result.userName!,
      };
    },
    async unlock(input: unknown) {
      const data = v.parse(cashierUnlockInput, input);
      const d = await credential(data.deviceId, data.deviceToken);
      if (orgId && d.orgId !== orgId.toLowerCase())
        throw new DeviceError("Invalid device credential");
      const result = await registerUnlock(
        db,
        { orgId: d.orgId, deviceId: d.id, branchId: d.branchId, appVersion },
        data,
      );
      if (!("change" in result)) throw new DeviceError(result.error, result.status);
      return { userId: result.userId, lockedUntil: result.lockedUntil };
    },
    revoke: (p: DevicePrincipal, input: unknown) =>
      revokeCommand(db, ctx(p), v.parse(revokeDeviceInput, input)),
    async resolveDevicePrincipal(request: Request): Promise<DevicePrincipal | null> {
      // A cashier proof, or an offline session's: its parent's proof, a dot and its own id.
      const token = request.headers
        .get("authorization")
        ?.match(/^Bearer ([0-9a-f]{64}(?:\.[0-9a-f-]{36})?)$/)?.[1];
      const deviceToken = request.headers.get("x-shopper-device-token");
      if (!token || !deviceToken) return null;
      const [row] = await db
        .select({ session: cashierSession, device, role })
        .from(cashierSession)
        .innerJoin(
          device,
          and(
            eq(device.id, cashierSession.deviceId),
            eq(device.orgId, cashierSession.orgId),
            eq(device.branchId, cashierSession.branchId),
          ),
        )
        .innerJoin(
          deviceCredential,
          and(eq(deviceCredential.deviceId, device.id), eq(deviceCredential.orgId, device.orgId)),
        )
        .innerJoin(
          member,
          and(
            eq(member.orgId, cashierSession.orgId),
            eq(member.userId, cashierSession.userId),
            eq(member.roleId, cashierSession.roleId),
          ),
        )
        .innerJoin(role, and(eq(role.orgId, member.orgId), eq(role.id, member.roleId)))
        .where(
          and(
            eq(cashierSession.tokenHash, await digest(token)),
            gt(cashierSession.expiresAt, new Date()),
            isNull(cashierSession.revokedAt),
            eq(deviceCredential.tokenHash, await digest(deviceToken)),
            isNull(deviceCredential.revokedAt),
          ),
        );
      if (row && orgId && row.session.orgId !== orgId.toLowerCase()) return null;
      return row
        ? {
            orgId: row.session.orgId,
            userId: row.session.userId,
            roleId: row.role.id,
            roleName: row.role.name,
            deviceId: row.device.id,
            branchId: row.device.branchId,
            ...(row.session.parentSessionId && { sessionPermissions: row.session.permissions }),
          }
        : null;
    },
  };
}
