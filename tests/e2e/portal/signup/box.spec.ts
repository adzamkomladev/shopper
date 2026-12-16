import { test, expect } from "@playwright/test";
import { readFile } from "node:fs/promises";
import { generateKey } from "@shopper/core/licence";
import { newRegistration, verifyFromEmail, submitPassword } from "../../../support/publicauth/flow";
import { waitForPublicSlot } from "../../../support/publicauth/slots";
import { inspectSignup } from "../../../support/publicauth/sizes";

test("buy a Box, activate it, and save the signed licence again", async ({
  page,
  request,
}, info) => {
  const errors: string[] = [];
  page.on("pageerror", (error) => errors.push(error.message));
  page.on("console", (m) => {
    if (m.type() === "error") errors.push(m.text());
  });
  const data = newRegistration();
  await page.goto("/signup?offer=box");
  await page.getByLabel("Your name").fill(data.name);
  await page.getByLabel("Email").fill(data.email);
  await page.getByLabel("Shop name").fill(data.shopName);
  await page.getByLabel("Shop code").fill(data.shopCode);
  await waitForPublicSlot();
  await page.keyboard.press("Enter");
  await expect(page.getByText(/pay for the licence/)).toBeVisible();
  await expect(page.getByText(/Box installer/)).toBeVisible();
  await verifyFromEmail(page, request, data);
  await expect(page.getByText(/continue to setup or licence payment/)).toBeVisible();
  await submitPassword(page);
  await expect(page).toHaveURL(/\/billing\/licence/);
  await expect(page.getByRole("button", { name: /Pay with Paystack/ })).toBeVisible();
  await expect(page.getByText(/31,200/)).toBeVisible();
  await page.getByLabel("Additional registers").fill("2");
  await page.getByLabel("Prepay three years").check();
  await expect(page.getByText(/50,400/)).toBeVisible();
  await inspectSignup(page, info, "buy");
  await page.context().setOffline(true);
  await expect(page.getByRole("button", { name: /Pay with Paystack/ })).toBeDisabled();
  await page.context().setOffline(false);
  await expect(page.getByRole("button", { name: /Pay with Paystack/ })).toBeEnabled();
  await page.keyboard.press("p");
  await expect(page.getByRole("button", { name: "Pay now" })).toBeVisible();
  await page.goto("/billing/licence");
  await expect(page.getByRole("heading", { name: "Confirming your payment" })).toBeVisible();
  await inspectSignup(page, info, "waiting");
  await page.keyboard.press("p");
  await page.getByRole("button", { name: "Pay now" }).click();
  const input = page.getByLabel("Request code");
  await expect(input).toBeVisible();
  await expect(page.getByRole("link", { name: "Box installer" })).toHaveAttribute(
    "href",
    /X-Amz-Expires=900/,
  );
  await inspectSignup(page, info, "activate");
  await page.keyboard.press("a");
  await expect(input).toBeFocused();
  const key = await generateKey();
  const machine = "b".repeat(64);
  await input.fill(
    Buffer.from(JSON.stringify({ machine, key: key.publicKey })).toString("base64url"),
  );
  await page.keyboard.press("Tab");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("link", { name: /Download licence.json/ })).toBeVisible();
  await inspectSignup(page, info, "issued");
  const file = page.waitForEvent("download");
  await page.keyboard.press("d");
  const saved = await file;
  expect(saved.suggestedFilename()).toBe("licence.json");
  expect(JSON.parse(await readFile(await saved.path(), "utf8"))).toMatchObject({
    machine,
    key: key.publicKey,
    format: "lic/1",
    site: data.shopName,
    terminals: 7,
  });
  await page.keyboard.press("m");
  await expect(input).toBeFocused();
  await inspectSignup(page, info, "move");
  const replacement = "c".repeat(64);
  await input.fill(
    Buffer.from(
      JSON.stringify({ machine: replacement, key: (await generateKey()).publicKey }),
    ).toString("base64url"),
  );
  await page.keyboard.press("Tab");
  await page.keyboard.press("Enter");
  await expect(input).toBeHidden();
  const moved = page.waitForEvent("download");
  await page.keyboard.press("d");
  expect(JSON.parse(await readFile(await (await moved).path(), "utf8")).machine).toBe(replacement);
  expect(errors).toEqual([]);
});
