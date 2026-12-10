// v1.5 Day 53: Shopper staff watch every on-prem box selling online through its relay — alive or silent, how far
// behind, how many paid orders wait for it — and switch its Online Orders add-on. The e2e cloud has no enrolled box,
// so the list is replayed; the empty state is the real answer.
import { expect, test, type ConsoleMessage, type Page, type Request } from "@playwright/test";
import { E2E_STAFF } from "../../../tooling/database/e2e";
import { shoot } from "../../support/customers/shots";
import { SIZES, heading, replay } from "../../support/payments/screens";

test.describe.configure({ timeout: 180_000 });

const minutesAgo = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();
const box = (fields: Record<string, unknown>) => ({
  licenceId: "01930000-0000-7000-8000-00000000a001",
  orgId: "01930000-0000-7000-8000-00000000b001",
  site: "Osu Mart",
  onlineOrders: true,
  revokedAt: null,
  maintenanceUntil: "2027-06-30",
  lastSeenAt: minutesAgo(1),
  publishLagMs: 840,
  lastPublishedAt: minutesAgo(12),
  waiting: 0,
  oldestWaitingAt: null,
  billing: "active",
  ...fields,
});
const relays = [
  box({
    licenceId: "01930000-0000-7000-8000-00000000a002",
    orgId: "01930000-0000-7000-8000-00000000b002",
    site: "Kumasi Fresh",
    lastSeenAt: minutesAgo(26),
    waiting: 3,
    oldestWaitingAt: minutesAgo(24),
    billing: "read_only",
  }),
  box({}),
  box({
    licenceId: "01930000-0000-7000-8000-00000000a003",
    orgId: "01930000-0000-7000-8000-00000000b003",
    site: "Tema Corner",
    onlineOrders: false,
    publishLagMs: null,
    billing: null,
  }),
];

async function signIn(page: Page) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(E2E_STAFF.email);
  await page.getByLabel("Password").fill(E2E_STAFF.password);
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/kyb/);
}
const watch = (page: Page) => {
  const errors: ConsoleMessage[] = [];
  page.on("console", (message) => message.type() === "error" && errors.push(message));
  return errors;
};

test("with no box enrolled the page says so, and L opens it from anywhere", async ({
  page,
}, info) => {
  const errors = watch(page);
  await signIn(page);
  // Keys reach the shell once focus is inside it, as after any click.
  await page.getByRole("main").click();
  await page.keyboard.press("l");
  await expect(page).toHaveURL(/\/relays$/);
  await expect(heading(page, "Relays")).toBeVisible();
  await expect(page.getByText("No boxes enrolled yet")).toBeVisible();
  await expect(page.getByRole("link", { name: "Relays" })).toHaveAttribute("aria-current", "page");
  await shoot(page, info, "admin-relays-empty", { sizes: SIZES });
  expect(errors.map((message) => message.text())).toEqual([]);
});

test("each box shows whether it is alive, how far behind it is and what waits for it; the add-on switches", async ({
  page,
}, info) => {
  const errors = watch(page);
  const sent: Request[] = [];
  await signIn(page);
  let answer = relays;
  await page.route(
    (url) => url.pathname.endsWith("/api/platform/relays"),
    (route) => route.fulfill({ json: answer }),
  );
  await page.goto("/relays");
  const kumasi = page.getByRole("row").filter({ hasText: "Kumasi Fresh" });
  await expect(kumasi.getByText("Silent")).toBeVisible();
  await expect(kumasi.getByText("oldest 24 min ago")).toBeVisible();
  await expect(kumasi.getByText("Unpaid", { exact: true })).toBeVisible();
  const osu = page.getByRole("row").filter({ hasText: "Osu Mart" });
  await expect(osu.getByText("Live")).toBeVisible();
  await expect(osu.getByText("840 ms")).toBeVisible();
  const tema = page.getByRole("row").filter({ hasText: "Tema Corner" });
  await expect(tema.getByText("Add-on off")).toBeVisible();
  await expect(tema.getByText("Not reported")).toBeVisible();
  await shoot(page, info, "admin-relays", { sizes: SIZES });

  // Keyboard: focus Osu's switch, Space turns its add-on off; the list is read again.
  await replay(
    page,
    `/platform/relays/${relays[1]!.licenceId}`,
    { licenceId: relays[1]!.licenceId, onlineOrders: false },
    sent,
  );
  answer = [relays[0]!, box({ onlineOrders: false }), relays[2]!];
  const toggle = page.getByRole("switch", { name: "Online Orders for Osu Mart" });
  await toggle.focus();
  await page.keyboard.press("Space");
  await expect(page.getByText("Online Orders is off for Osu Mart")).toBeVisible();
  await expect(toggle).not.toBeChecked();
  expect(sent.find((request) => request.method() === "PATCH")?.postDataJSON()).toEqual({
    onlineOrders: false,
  });
  expect(errors.map((message) => message.text())).toEqual([]);
});
