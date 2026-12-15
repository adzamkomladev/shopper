import { test, expect } from "vite-plus/test";
import { buildInfo } from "@shopper/config";
import { buyer } from "../../../support/billing/licence";

test("downloads require a paid Box account and point at the running release", async () => {
  const owner = await buyer();
  const path = "/billing/downloads";
  expect((await (await buyer("cloud")).call(path)).status).toBe(402);
  expect((await owner.call(path)).status).toBe(402);
  const row = await (await owner.open()).json();
  expect((await owner.call(path)).status).toBe(402);
  expect((await owner.pay(row.reference, row.amount)).status).toBe(200);
  const response = await owner.call(path);
  expect(response.status).toBe(200);
  const links = await response.json();
  const version = buildInfo.version;
  expect(links.installer).toContain(`/v${version}/shopper-box-installer-${version}.run`);
  expect(links.update).toContain(`/v${version}/shopper-box-update-${version}.tgz`);
  expect(links.image).toContain(`/v${version}/shopper-box-image-${version}.tar`);
  expect(links.compose).toContain(`/v${version}/compose.yml`);
  expect(links.init).toContain(`/v${version}/init.sh`);
  expect(links.env).toContain(`/v${version}/.env.example`);
  expect(links.till).toMatch(/^https:.*\.exe$/);
});
