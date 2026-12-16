import { test, expect } from "@playwright/test";
import { newRegistration, verifyFromEmail, submitPassword } from "../../../support/publicauth/flow";
import { inspectSignup } from "../../../support/publicauth/sizes";
import { waitForPublicSlot } from "../../../support/publicauth/slots";

test("choose Cloud by keyboard and enter setup", async ({ page, request }, info) => {
  const data = newRegistration();
  await page.goto("/signup?offer=box");
  const box = page.getByRole("button", { name: /^Box/ });
  await expect(box).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByText(/local network/)).toBeVisible();
  await box.focus();
  await page.keyboard.press("Shift+Tab");
  await page.keyboard.press("Space");
  await expect(page.getByRole("button", { name: /^Cloud/ })).toHaveAttribute(
    "aria-pressed",
    "true",
  );
  await inspectSignup(page, info, "offers");
  await expect(page.getByText(/monthly per store and register/)).toBeVisible();
  await page.getByLabel("Your name").fill(data.name);
  await page.getByLabel("Email").fill(data.email);
  await page.getByLabel("Shop name").fill(data.shopName);
  await page.getByLabel("Shop code").fill(data.shopCode);
  await waitForPublicSlot();
  await page.keyboard.press("Enter");
  await expect(page.getByText(/first branch/)).toBeVisible();
  await verifyFromEmail(page, request, data);
  await expect(page.getByText(/continue to setup or licence payment/)).toBeVisible();
  await submitPassword(page);
  await expect(page).toHaveURL(/\/setup/);
  await expect(page.getByRole("heading", { name: "Get your shop ready" })).toBeVisible();
});
