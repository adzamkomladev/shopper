import { expect, test } from "@playwright/test";
import { BOX_LICENCE, BOX_LICENCE_TERMS, invoiceAmount } from "@shopper/core/billing";
import { formatGHS, fromDecimal } from "@shopper/money";
import { shoot } from "../../support/customers/shots";

test("a shop owner compares offers and can reach either signup by keyboard", async ({
  page,
}, info) => {
  const errors: string[] = [];
  page.on("pageerror", (error) => errors.push(error.message));
  page.on("console", (message) => {
    if (message.type() === "error") errors.push(message.text());
  });
  const response = await page.goto("/");
  expect(await response?.text()).toContain("Start with Cloud");
  const cloud = page.getByRole("link", { name: "Start with Cloud" });
  const box = page.getByRole("link", { name: "Buy a box licence" });
  await expect(page.getByRole("article", { name: "Cloud" })).toContainText(
    formatGHS(invoiceAmount([1])),
  );
  const licence = page.getByRole("article", { name: "Box" });
  await expect(licence).toContainText(formatGHS(BOX_LICENCE));
  await expect(licence).toContainText(formatGHS(fromDecimal("26000")));
  await expect(page.getByText(/exclude.*VAT/i).first()).toBeVisible();
  await expect(licence).toContainText(`${BOX_LICENCE_TERMS.terminals} registers`);
  const signup = "https://shopper-staging.temtem.dev/signup?offer=";
  await expect(cloud).toHaveAttribute("href", signup + "cloud");
  await expect(box).toHaveAttribute("href", signup + "box");
  await page.keyboard.press("Tab");
  await page.keyboard.press("Tab");
  await expect(cloud).toBeFocused();
  await page.keyboard.press("Tab");
  await expect(box).toBeFocused();
  await cloud.hover();
  await shoot(page, info, "landing", {
    sizes: [
      [1920, 1080],
      [1440, 900],
      [1366, 768],
      [768, 1024],
      [390, 844],
    ],
  });
  await page.keyboard.press("Tab");
  await page.keyboard.press("Enter");
  await expect(page.getByText(/Tills keep selling/)).toBeVisible();
  expect(errors).toEqual([]);
});
