import { expect, test } from "@playwright/test";

test.use({ baseURL: process.env.SHOPPER_WEB_URL || "http://127.0.0.1:5180" });

test("a customer merge mismatch is recoverable and archive can retry after a lost response", async ({
  page,
}) => {
  await page.goto("/sign-in");
  await page.getByLabel("Email").fill("ama@makola.test");
  await page.getByLabel("Password").fill("makola-owner");
  await page.keyboard.press("Enter");
  await page.waitForURL((url) => !url.pathname.includes("sign-in"));
  const suffix = Date.now().toString();
  const name = `Browser merge ${suffix}`;
  const phone = `024${suffix.slice(-7)}`;
  await page.goto("/manage?section=customers");
  await page.getByRole("button", { name: "Add customer" }).click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Customer name").fill(name);
  await dialog.getByLabel("Phone").fill(phone);
  await dialog.getByRole("button", { name: "Add customer" }).click();
  await expect(dialog).toBeHidden();
  const row = page.locator("li").filter({ hasText: name });
  await row.getByRole("button", { name: "Merge into another customer" }).click();
  await dialog.getByLabel("Phone of customer to keep").fill("0244111222");
  await dialog.getByLabel("Exact name of customer to keep").fill("Wrong name");
  await dialog.getByRole("button", { name: "Merge into another customer" }).click();
  await dialog.getByRole("button", { name: "Confirm: Merge into another customer" }).click();
  await expect(dialog.getByRole("alert")).toBeVisible();
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(row).toBeVisible();
  await row.getByRole("button", { name: "Archive customer" }).click();
  await page.route("**/manage", async (route) => {
    if (route.request().method() === "POST") {
      await route.abort();
      return;
    }
    await route.continue();
  });
  await dialog.getByRole("button", { name: "Archive customer" }).click();
  await expect(dialog.getByRole("alert")).toContainText(/may or may not|did not answer/i);
  await page.unroute("**/manage");
  await dialog.getByRole("button", { name: "Try again" }).click();
  await expect(dialog).toBeHidden();
  await expect(row).toContainText("Archived");
  await row.getByRole("button", { name: "Bring back" }).click();
  await dialog.getByRole("button", { name: "Bring back" }).click();
  await expect(dialog).toBeHidden();
  await expect(row.getByRole("button", { name: "Archive customer" })).toBeVisible();
});
