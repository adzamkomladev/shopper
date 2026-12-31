import { expect, test } from "@playwright/test";
import path from "node:path";

test.use({ baseURL: process.env.SHOPPER_WEB_URL || "http://127.0.0.1:5180" });

test("an owner selects an Excel workbook, checks it, and imports its products", async ({
  page,
}) => {
  await page.goto("/sign-in");
  await page.getByLabel("Email").fill("ama@makola.test");
  await page.getByLabel("Password").fill("makola-owner");
  await page.keyboard.press("Enter");
  await page.waitForURL((url) => !url.pathname.includes("sign-in"));
  await page.goto("/manage?section=catalogue");
  await page.getByRole("button", { name: "Import products" }).click();
  const form = page.getByRole("dialog");
  for (const [width, height] of [
    [1920, 1080],
    [1440, 900],
    [1366, 768],
    [768, 1024],
    [390, 844],
  ]) {
    await page.setViewportSize({ width, height });
    await expect(form).toBeVisible();
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
    if (process.env.SHOPPER_SCREENSHOTS)
      await page.screenshot({
        path: path.join(process.env.SHOPPER_SCREENSHOTS, `workbook-${width}.png`),
      });
  }
  await form
    .locator("input[type=file]")
    .setInputFiles(path.resolve("../../../fixtures/office", "formula.xlsx"));
  await form.getByRole("button", { name: "Check rows" }).click();
  await expect(form.getByRole("alert")).toContainText(/formula/i);
  await form
    .locator("input[type=file]")
    .setInputFiles(path.resolve("../../../fixtures/office", "catalogue.xlsx"));
  await form.getByRole("button", { name: "Check rows" }).click();
  await expect(form).toContainText(/1\s+(product\s+)?(to\s+)?create|create\D+1/i);
  await form
    .locator("input[type=file]")
    .setInputFiles({
      name: "too-large.xlsx",
      mimeType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
      buffer: Buffer.alloc(1048577),
    });
  await expect(form.getByRole("alert")).toContainText(/size|large|1 mi?b/i);
  const commit = form.getByRole("button", { name: "Import products" });
  if (await commit.count()) await expect(commit).toBeDisabled();
  await form
    .locator("input[type=file]")
    .setInputFiles(path.resolve("../../../fixtures/office", "catalogue.xlsx"));
  await form.getByRole("button", { name: "Check rows" }).click();
  await form.getByRole("button", { name: "Import products" }).click();
  await expect(form).toBeHidden();
  await page.goto("/manage?section=catalogue&search=OFFICE-XLSX");
  await expect(page.getByText("Workbook tea")).toBeVisible();
  await expect(page.getByText("GH₵ 12.50")).toBeVisible();
});
