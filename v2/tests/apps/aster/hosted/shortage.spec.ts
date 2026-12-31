import { completeChallenge } from "../../../support/challenge";
import { expect, test } from "@playwright/test";

test.use({ baseURL: process.env.SHOPPER_HOSTED });

test("a paid order with a shortage shows adjusted goods and refund due after handover", async ({
  browser,
  page,
}) => {
  await completeChallenge(page);
  await page.goto("/shop/makola?q=Milo");
  await page.getByRole("button", { name: /Add Milo tin 400 g/ }).click();
  await page.getByRole("link", { name: /Basket/ }).click();
  await page.getByRole("button", { name: "One more Milo tin 400 g" }).click();
  await expect(page.getByLabel("Quantity of Milo tin 400 g")).toHaveValue("2");
  await page.getByRole("link", { name: "Checkout" }).click();
  await page.getByLabel("Your name").fill("Shortage test guest");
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
  await owner.goto("/manage?section=orders&search=Shortage%20test%20guest");
  const order = owner.locator("li").filter({ hasText: "Shortage test guest" });
  const dialog = owner.getByRole("dialog");
  for (const action of ["Accept order", "Start picking"]) {
    await order.getByRole("button", { name: action }).click();
    await dialog.getByRole("button", { name: action }).click();
    await expect(dialog).toBeHidden();
  }
  await order.getByRole("button", { name: "Record or correct a pick" }).click();
  await dialog.getByLabel("Original quantity picked (0 if none)").fill("3");
  await dialog.getByRole("button", { name: "Record or correct a pick" }).click();
  await expect(dialog.getByRole("alert")).toContainText(/quantity|ordered/i);
  await dialog.getByLabel("Original quantity picked (0 if none)").fill("1");
  await dialog.getByRole("button", { name: "Record or correct a pick" }).click();
  await expect(dialog).toBeHidden();
  await expect(order).toContainText(/picked 1/i);
  await order.getByRole("button", { name: "Confirm picks and mark ready" }).click();
  await dialog.getByRole("button", { name: "Confirm picks and mark ready" }).click();
  await expect(dialog).toBeHidden();
  await page.reload();
  await expect(page.getByRole("heading", { name: "Ready", exact: true })).toBeVisible();
  const items = page.getByRole("region", { name: "Items" });
  await expect(items).toContainText("1 × Milo tin 400 g");
  await expect(items).toContainText("68.90");
  await expect(page.getByText(/refund is due/i)).toBeVisible();
  if (process.env.SHOPPER_SHOTS)
    await page.screenshot({ path: `${process.env.SHOPPER_SHOTS}/shortage-ready.png` });
  await order.getByRole("button", { name: "Confirm handover" }).click();
  await dialog.getByRole("button", { name: "Confirm handover" }).click();
  await expect(dialog).toBeHidden();
  await page.reload();
  await expect(page.getByRole("heading", { name: "Completed" })).toBeVisible();
  await owner.reload();
  await expect(order.getByRole("button", { name: "Confirm handover" })).toHaveCount(0);
  await expect(items).toContainText("68.90");
  await page.reload();
  await expect(items).toContainText("1 × Milo tin 400 g");
  await expect(items).toContainText("68.90");
  await owner.close();
});
