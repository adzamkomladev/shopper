import { expect, test } from "@playwright/test";

test.use({ baseURL: process.env.SHOPPER_WEB_URL || "http://127.0.0.1:5180" });

test("a partial stocktake cannot post and may be cancelled", async ({ page }) => {
  await page.goto("/sign-in");
  await page.getByLabel("Email").fill("ama@makola.test");
  await page.getByLabel("Password").fill("makola-owner");
  await page.keyboard.press("Enter");
  await page.waitForURL((url) => !url.pathname.includes("sign-in"));
  await page.goto("/manage?section=takes");
  await page.getByRole("button", { name: "Start stocktake" }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByRole("button", { name: "Start stocktake" }).click();
  await expect(dialog).toBeHidden();
  await page.goto("/manage?section=sheet&search=MILO-400");
  const item = page.locator("li").filter({ hasText: "Milo tin 400 g" });
  await item.getByRole("button", { name: "Record count" }).click();
  await dialog.getByLabel("Counted quantity").fill("2");
  await dialog.getByRole("button", { name: "Record count" }).click();
  await expect(dialog).toBeHidden();
  await expect(item).toContainText("2");
  await page.goto("/manage?section=takes");
  const take = page
    .locator("li")
    .filter({ has: page.getByRole("button", { name: "Post stocktake" }) });
  await take.getByRole("button", { name: "Post stocktake" }).click();
  await dialog.getByRole("button", { name: "Post stocktake" }).click();
  await expect(dialog.getByRole("alert")).toContainText(/remaining|finish/i);
  await dialog.getByRole("button", { name: /close|cancel/i }).click();
  await take.getByRole("button", { name: "Cancel stocktake" }).click();
  await dialog.getByRole("button", { name: "Cancel stocktake" }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText(/cancelled/i).first()).toBeVisible();
  await page.goto("/manage?section=valuation&search=MILO-400");
  await expect(page.getByText("Milo tin 400 g")).toBeVisible();
  await page.goto("/manage?section=movements&search=MILO-400");
  await expect(page.getByRole("heading", { name: "Stock movements" })).toBeVisible();
});
