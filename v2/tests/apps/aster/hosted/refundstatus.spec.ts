import { completeChallenge } from "../../../support/challenge";
import { expect, test } from "@playwright/test";

test.use({ baseURL: process.env.SHOPPER_HOSTED });

test("a declined paid order does not say refunded before the provider completes the refund", async ({
  browser,
  page,
}) => {
  await completeChallenge(page);
  await page.goto("/shop/makola?q=Milo");
  await page.getByRole("button", { name: /Add Milo tin 400 g/ }).click();
  await page.getByRole("link", { name: /Basket/ }).click();
  await page.getByRole("link", { name: "Checkout" }).click();
  await page.getByLabel("Your name").fill("Refund test guest");
  await page.getByLabel("Phone", { exact: true }).fill("0244000456");
  await page.getByRole("button", { name: "Place order" }).click();
  await page.getByText("Mobile money", { exact: true }).click();
  await page.getByLabel("Mobile money number").fill("0249990021");
  await page.getByRole("button", { name: "Continue to payment" }).click();
  await page.getByLabel("Code from your mobile network").fill("501238", { timeout: 15000 });
  await page.getByRole("button", { name: "Confirm code" }).click();
  await expect(page.getByRole("heading", { name: "Paid" })).toBeVisible();
  const owner = await browser.newPage({ baseURL: process.env.SHOPPER_HOSTED });
  await owner.goto("/sign-in");
  await owner.getByLabel("Shop code").fill("makola");
  await owner.getByLabel("Email").fill("ama@makola.test");
  await owner.getByLabel("Password").fill("makola-owner");
  await owner.getByRole("button", { name: "Sign in" }).click();
  await owner.waitForURL((url) => !url.pathname.includes("sign-in"));
  await owner.goto("/manage?section=orders&search=Refund%20test%20guest");
  const order = owner.locator("li").filter({ hasText: "Refund test guest" });
  await order.getByRole("button", { name: "Decline and refund" }).click();
  await owner.getByRole("dialog").getByRole("button", { name: "Decline and refund" }).click();
  await expect(owner.getByRole("dialog")).toBeHidden();
  await page.reload();
  await expect(page.getByText(/refund is due/i)).toBeVisible();
  await expect(page.getByRole("heading", { name: "Refunded", exact: true })).toHaveCount(0);
  await expect(page.getByRole("listitem").filter({ hasText: /^Refunded/ })).toHaveCount(0);
  await owner.close();
});
