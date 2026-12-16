import { expect, test } from "@playwright/test";
import { expectNoSeriousAxe } from "../../../support/e2e";

test("the signed-out theme control stays separate from tall cards and works by keyboard", async ({
  page,
}, info) => {
  await page.emulateMedia({ colorScheme: "light" });
  await page.goto("/signup");
  await expect(page.getByLabel("Your name")).toBeFocused();
  await expect(page.locator('head link[rel="icon"]')).toHaveAttribute("type", "image/svg+xml");
  const theme = page.getByRole("button", { name: "Theme" });
  await page.keyboard.press("Shift+Tab");
  await page.keyboard.press("Shift+Tab");
  await page.keyboard.press("Shift+Tab");
  await expect(theme).toBeFocused();
  const background = () => page.evaluate(() => getComputedStyle(document.body).backgroundColor);
  const light = await background();
  await page.keyboard.press("Enter");
  await page.getByRole("menuitemradio", { name: "Dark" }).press("Enter");
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  expect(await background()).not.toBe(light);
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  await expect(page.getByLabel("Your name")).toBeVisible();
  await theme.click();
  await page.getByRole("menuitemradio", { name: "Light" }).click();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "light");
  expect(await background()).toBe(light);
  for (const [width, height] of [
    [1920, 1080],
    [1440, 900],
    [1366, 768],
    [768, 1024],
    [390, 844],
  ] as const) {
    await page.setViewportSize({ width, height });
    await expectNoSeriousAxe(page);
    const picker = await theme.boundingBox();
    expect(picker?.height).toBe(36);
    expect((await page.getByRole("main").boundingBox())?.y).toBeGreaterThan(
      picker!.y + picker!.height,
    );
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width);
    await page.screenshot({ path: info.outputPath(`theme-${width}.png`), fullPage: true });
  }
});

test("the guidance follows the selected plan", async ({ page }) => {
  await page.goto("/signup");
  await expect(page.getByText(/monthly per store and register/)).toBeVisible();
  await page.getByRole("button", { name: /^Box/ }).click();
  await expect(page.getByRole("button", { name: /^Cloud/ })).toHaveAttribute(
    "aria-pressed",
    "false",
  );
  await expect(page.getByRole("button", { name: /^Box/ })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByText(/local network/)).toBeVisible();
});
