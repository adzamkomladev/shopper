import { expect, test } from "vite-plus/test";
import { dockerBox } from "../../../support/installer/docker";

test("the sealed box serves setup through Caddy and keeps its licence request across a cold restart", async () => {
  const site = await dockerBox();
  try {
    const request = async () => {
      await site.start();
      expect(site.compose("logs", "mdns")).toContain("shopper.local");
      expect(site.compose("exec", "-T", "box", "shopper-box", "doctor")).toContain("doctor.ok");
      expect(site.get("/setup")).toContain("<title>Shopper</title>");
      const code = JSON.parse(site.get("/api/install")).licence.request;
      expect(JSON.parse(Buffer.from(code, "base64url").toString()).machine).toMatch(
        /^[a-f0-9]{64}$/,
      );
      return code;
    };
    const before = await request();
    site.compose("down");
    expect(await request()).toBe(before);
  } finally {
    await site.destroy();
  }
});
