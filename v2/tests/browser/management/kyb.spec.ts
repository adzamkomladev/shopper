import { expect, test } from "@playwright/test";
import path from "node:path";

test.use({ baseURL: process.env.SHOPPER_WEB_URL || "http://127.0.0.1:5180" });

test("an owner uploads business evidence and submits it for review", async ({ page }) => {
  await page.goto("/sign-in");
  await page.getByLabel("Email").fill("ama@makola.test");
  await page.getByLabel("Password").fill("makola-owner");
  await page.keyboard.press("Enter");
  await page.waitForURL((url) => !url.pathname.includes("sign-in"));
  await page.goto("/manage?section=kyb");
  await page.getByRole("button", { name: "Submit for review" }).click();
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
        path: path.join(process.env.SHOPPER_SCREENSHOTS, `kyb-${width}.png`),
      });
  }
  await form.getByLabel("Registered name").fill("Test Market");
  await form.getByLabel("Registration number").fill("CS123456");
  await form.getByLabel("Business TIN").fill("C0012345678");
  await form.getByLabel("Bank or mobile money").selectOption("030100");
  await form.getByLabel("Account or wallet number").fill("0123456789");
  await form.getByLabel("Director name").fill("Ama Mensah");
  await form.getByLabel("Ghana Card number").fill("GHA-123456789-0");
  await form.getByLabel("Card expires on").fill("2035-01-01");
  for (const [label, file] of [
    ["Registration certificate", "registration.pdf"],
    ["TIN certificate", "tin.pdf"],
    ["Director Ghana Card", "card.pdf"],
  ]) {
    await form.getByLabel(label).setInputFiles(path.resolve("..", "fixtures", "office", file));
  }
  await form.getByRole("button", { name: "Submit for review" }).click();
  await form.getByRole("button", { name: "Confirm: Submit for review" }).click();
  await expect(form).toBeHidden();
  await expect(page.getByText(/^(submitted|in_review)$/i)).toBeVisible();
});
