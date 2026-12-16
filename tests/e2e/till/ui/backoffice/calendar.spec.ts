import { expect, test } from "@playwright/test";
import { mockRegister, openShell } from "./api";

test("the dashboard calendar stays reachable on a short screen", async ({ page }, info) => {
  await page.setViewportSize({ width: 844, height: 390 });
  await mockRegister(page);
  await openShell(page, "Dashboard");
  const from = page.getByRole("textbox", { name: "From", exact: true });
  await from.press("Alt+ArrowDown");
  const calendar = page.locator('[data-slot="popover-content"]');
  await expect(calendar).toBeInViewport({ ratio: 1 });
  await page.keyboard.press("ArrowDown");
  await page.keyboard.press("ArrowDown");
  await expect(calendar.locator(":focus")).toBeInViewport({ ratio: 1 });
  await page.screenshot({ path: info.outputPath("calendar.png") });
  await page.keyboard.press("Escape");
  await expect(from).toBeFocused();
});
