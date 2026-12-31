import { expect, test } from "@playwright/test";
import path from "node:path";

test.use({ baseURL: process.env.SHOPPER_WEB_URL || "http://127.0.0.1:5180" });

test("an owner sees how to recover when private evidence storage is unavailable", async ({
  page,
}) => {
  await page.goto("/sign-in");
  await page.getByLabel("Email").fill("ama@makola.test");
  await page.getByLabel("Password").fill("makola-owner");
  await page.keyboard.press("Enter");
  await page.waitForURL((url) => !url.pathname.includes("sign-in"));
  await page.goto("/manage?section=kyb");
  await page.getByRole("button", { name: "Submit for review" }).click();
  const form = page.getByRole("dialog");
  const response = page.waitForResponse(
    (response) =>
      response.url().endsWith("/manage/kyb/upload") && response.request().method() === "POST",
  );
  await form
    .getByLabel("Registration certificate")
    .setInputFiles(path.resolve("../../../fixtures/office", "registration.pdf"));
  expect((await response).status()).toBe(503);
  await expect(form.getByRole("alert")).toContainText(/storage|unavailable|configure/i);
  await expect(form.getByRole("button", { name: "Submit for review" })).toBeDisabled();
});
