import { afterAll, beforeAll, describe, expect, test } from "vite-plus/test";
import { sql } from "drizzle-orm";
import { v7 } from "uuid";
import { generateKey, issueLicence, signedRequest, verify } from "@shopper/core/licence";
import { v2LicenceHost } from "../../support/licence/v2host";

describe.skipIf(!process.env.SHOPPER_TEST_V2_BOX)("v1 licence check-in against v2", () => {
  let server: Awaited<ReturnType<typeof v2LicenceHost>>;
  let issuer: Awaited<ReturnType<typeof generateKey>>;
  let key: Awaited<ReturnType<typeof generateKey>>;
  let licence: Awaited<ReturnType<typeof issueLicence>>;
  beforeAll(async () => {
    issuer = await generateKey();
    key = await generateKey();
    licence = await issueLicence(issuer.privateKey, {
      id: v7(),
      org: v7(),
      site: "Test shop",
      machine: "a".repeat(64),
      key: key.publicKey,
      terminals: 2,
      issuedAt: new Date(Date.now() - 86_400_000).toISOString(),
      maintenanceUntil: "2030-12-31",
    });
    server = await v2LicenceHost(issuer.privateKey);
    await server.db.db.execute(sql`insert into org(id,name) values (${licence.org},'Test shop')`);
  }, 120_000);
  afterAll(async () => {
    await server?.close();
  });
  const request = async (signingKey = key.privateKey) =>
    fetch(
      await signedRequest({ key: signingKey, licence }, `${server.base}/licence/confirmations`, {
        method: "POST",
        body: "{}",
      }),
    );

  test("a valid manual licence gets an issuer-signed confirmation", async () => {
    const response = await request();
    expect(response.status).toBe(200);
    expect(response.headers.get("content-type")).toContain("application/json");
    const confirmation = (await response.json()) as {
      licence: string;
      confirmedAt: string;
      signature: string;
    };
    expect(confirmation.licence).toBe(licence.id);
    expect(
      await verify(
        issuer.publicKey,
        JSON.stringify(["confirm", licence.id, confirmation.confirmedAt]),
        confirmation.signature,
      ),
    ).toBe(true);
  });
  test("a signature from another machine is refused", async () => {
    expect((await request((await generateKey()).privateKey)).status).toBe(401);
  });
  test("an expired request signature is refused", async () => {
    const stale = await signedRequest(
      { key: key.privateKey, licence },
      `${server.base}/licence/confirmations`,
      { method: "POST", body: "{}" },
      new Date(Date.now() - 10 * 60_000),
    );
    expect((await fetch(stale)).status).toBe(401);
  });
  test("a changed licence file is refused", async () => {
    const altered = { ...licence, maintenanceUntil: "2099-12-31" };
    const forged = await signedRequest(
      { key: key.privateKey, licence: altered },
      `${server.base}/licence/confirmations`,
      { method: "POST", body: "{}" },
    );
    expect((await fetch(forged)).status).toBe(401);
  });
  test("a revoked licence is refused", async () => {
    await server.db.db
      .execute(sql`insert into licence_revocation(org_id,licence_id,replaced_by,reason,revoked_at)
      values (${licence.org},${licence.id},${v7()},'moved',now())`);
    try {
      expect((await request()).status).toBe(410);
    } finally {
      await server.db.db.execute(
        sql`delete from licence_revocation where licence_id=${licence.id}`,
      );
    }
  });
  test("a paid matching renewal returns the later signed licence", async () => {
    const renewed = await issueLicence(issuer.privateKey, {
      ...licence,
      maintenanceUntil: "2035-12-31",
    });
    await server.db.db
      .execute(sql`insert into licence_purchase(org_id,reference,amount,terminals,maintenance_months,status,checkout_url,paid_at,licence_id,machine,licence)
      values (${licence.org},${v7()},0,2,12,'paid','',now(),${licence.id},${licence.machine},${JSON.stringify(renewed)}::jsonb)`);
    const response = await request();
    expect(response.status).toBe(200);
    expect(response.headers.get("content-type")).toContain("application/json");
    expect(((await response.json()) as { renewed: unknown }).renewed).toEqual(renewed);
  });
});
