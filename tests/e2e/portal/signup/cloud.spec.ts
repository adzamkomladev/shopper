import { test, expect } from "@playwright/test";
import { newRegistration, verifyFromEmail, submitPassword } from "../../../support/publicauth/flow";
import { inspectSignup } from "../../../support/publicauth/sizes";
import { waitForPublicSlot } from "../../../support/publicauth/slots";

test("choose Cloud by keyboard and enter setup", async ({ page, request }, info) => {
  const data = newRegistration();
  await page.goto("/signup?offer=box");
  const box = page.getByRole("button", { name: /^Box/ });
  await expect(box).toHaveAttribute("aria-pressed", "true");
  await box.focus();
  await page.keyboard.press("Shift+Tab");
  await page.keyboard.press("Space");
  await expect(page.getByRole("button", { name: /^Cloud/ })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await inspectSignup(page, info, "offers");
  await page.getByLabel("Your name").fill(data.name);
  await page.getByLabel("Email").fill(data.email);
  await page.getByLabel("Shop name").fill(data.shopName);
  await page.getByLabel("Shop code").fill(data.shopCode);
  await waitForPublicSlot();
  await page.keyboard.press("Enter");
  await verifyFromEmail(page, request, data);
  await submitPassword(page);
  await expect(page).toHaveURL(/\/setup/);
});
