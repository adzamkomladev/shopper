import { expect, test } from "@playwright/test";

test.use({ baseURL: process.env.SHOPPER_WEB_URL || "http://127.0.0.1:5180" });

test("an owner edits a branch and configures online order fulfilment", async ({ page }) => {
  await page.goto("/sign-in");
  await page.getByLabel("Email").fill("ama@makola.test");
  await page.getByLabel("Password").fill("makola-owner");
  await page.keyboard.press("Enter");
  await page.waitForURL((url) => !url.pathname.includes("sign-in"));
  await page.goto("/manage?section=branches");
  await expect(page.getByRole("heading", { name: "Branches", exact: true })).toBeVisible();
  const row = page
    .locator("li")
    .filter({ has: page.getByRole("button", { name: "Edit branch" }) })
    .first();
  await row.getByRole("button", { name: "Edit branch" }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Alert phones").fill("not-a-phone");
  await dialog.getByRole("button", { name: "Edit branch" }).click();
  await expect(dialog.getByRole("alert")).toBeVisible();
  await dialog.getByLabel("Branch name").fill("Browser test branch");
  await dialog.getByLabel("Alert phones").fill("0241239876");
  await dialog.getByRole("button", { name: "Edit branch" }).click();
  await expect(dialog).toBeHidden();
  await page.reload();
  const edited = page.locator("li").filter({ hasText: "Browser test branch" });
  await edited.getByRole("button", { name: "Online orders" }).click();
  await dialog.getByLabel("Pickup").selectOption("yes");
  await dialog.getByLabel("Delivery", { exact: true }).selectOption("yes");
  await dialog.getByLabel("Delivery fee").fill("3.25");
  await dialog.getByLabel("Opens").fill("09:00");
  await dialog.getByLabel("Closes").fill("18:00");
  await dialog.getByLabel("Slot length").selectOption("30");
  await dialog.getByLabel("Capacity").fill("12");
  await dialog.getByLabel("Lead time").fill("45");
  await dialog.getByRole("button", { name: "Online orders" }).click();
  await expect(dialog).toBeHidden();
  await page.reload();
  await edited.getByRole("button", { name: "Online orders" }).click();
  await expect(dialog.getByLabel("Delivery fee")).toHaveValue("3.25");
  await expect(dialog.getByLabel("Opens")).toHaveValue("09:00");
  await expect(dialog.getByLabel("Capacity")).toHaveValue("12");
});
