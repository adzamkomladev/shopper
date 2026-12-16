import { expect, test } from "@playwright/test";
import { BOX_LICENCE, BOX_LICENCE_TERMS, invoiceAmount } from "@shopper/core/billing";
import { formatGHS, fromDecimal } from "@shopper/money";
import { shoot } from "../../support/customers/shots";

test("a shop owner compares offers and can reach either signup by keyboard", async ({
  page,
}, info) => {
  const errors: string[] = [];
  page.on("pageerror", (error) => errors.push(error.message));
  page.on("console", (message) => {
    if (message.type() === "error") errors.push(message.text());
  });
  const response = await page.goto("/");
  expect(await response?.text()).toContain("Start with Cloud");
  const cloud = page.getByRole("link", { name: "Start with Cloud" });
  const box = page.getByRole("link", { name: "Buy a box licence" });
  await expect(page.getByRole("article", { name: "Cloud" })).toContainText(
    formatGHS(invoiceAmount([1])),
  );
  const licence = page.getByRole("article", { name: "Box" });
  await expect(licence).toContainText(formatGHS(BOX_LICENCE));
  await expect(licence).toContainText(formatGHS(fromDecimal("26000")));
  await expect(page.getByText(/exclude.*VAT/i).first()).toBeVisible();
  await expect(licence).toContainText(`${BOX_LICENCE_TERMS.terminals} registers`);
  const signup = "https://shopper-staging.temtem.dev/signup?offer=";
  await expect(cloud).toHaveAttribute("href", signup + "cloud");
  await expect(box).toHaveAttribute("href", signup + "box");
  await page.getByRole("link", { name: "Compare plans" }).focus();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { name: "Where will your shop run?" })).toBeInViewport();
  await page.keyboard.press("Tab");
  const more = page.getByRole("button", { name: "Add a register" });
  await expect(more).toBeFocused();
  for (let count = 1; count < 6; count++) await page.keyboard.press("Enter");
  await expect(page.getByRole("article", { name: "Cloud" })).toContainText(
    formatGHS(invoiceAmount([6])),
  );
  await expect(licence).toContainText(formatGHS(fromDecimal("29500")));
  await page.keyboard.press("Tab");
  await expect(cloud).toBeFocused();
  await page.keyboard.press("Tab");
  await expect(box).toBeFocused();
  await cloud.hover();
  await shoot(page, info, "landing", {
    sizes: [
      [1920, 1080],
      [1440, 900],
      [1366, 768],
      [768, 1024],
      [390, 844],
    ],
  });
  await page.keyboard.press("Tab");
  await page.keyboard.press("Enter");
  await expect(page.getByText(/Tills keep selling/)).toBeVisible();
  expect(errors).toEqual([]);
});

test("short laptop windows show the whole receipt and both actions before scrolling", async ({
  page,
}, info) => {
  await page.goto("/");
  await page.evaluate(() => document.fonts.ready);
  for (const [width, height] of [
    [1324, 600],
    [1024, 540],
    [1280, 640],
    [1366, 768],
  ] as const) {
    await page.setViewportSize({ width, height });
    await page.screenshot({ path: info.outputPath(`hero-${width}-${height}.png`) });
    for (const control of [
      page.getByRole("link", { name: "Compare plans" }),
      page.getByRole("button", { name: "Take cash offline" }),
      page.getByRole("region", { name: "Try a sample sale" }),
    ]) {
      const box = await control.boundingBox();
      expect(box).not.toBeNull();
      expect
        .soft(box!.y + box!.height, `${width}×${height} ${control.toString()}`)
        .toBeLessThanOrEqual(height - 16);
    }
    expect(await page.evaluate(() => window.scrollY)).toBe(0);
  }
});

test("try an offline sale and keep the chosen theme on return", async ({ page }) => {
  await page.goto("/");
  await expect(page.locator("html")).toHaveCSS("scrollbar-width", "none");
  const theme = page.getByRole("button", { name: "Theme" });
  await theme.press("Enter");
  await page.getByRole("menuitemradio", { name: "Dark" }).press("Enter");
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  await page.getByRole("button", { name: "Take cash offline" }).press("Enter");
  await expect(page.getByRole("status")).toContainText("Saved on this till");
  await page.getByRole("button", { name: "Reconnect" }).press("Enter");
  await expect(page.getByRole("status")).toContainText("Synced");
  await page.getByRole("button", { name: "Try again" }).press("Enter");
  await expect(page.getByRole("button", { name: "Take cash offline" })).toBeVisible();
});
