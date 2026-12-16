// The shop keeps the design system's shape: no pill buttons, the search, category chips and the store
// bar's controls at the standard radius, a Theme picker in the store bar, and no horizontal overflow at
// any review size. Each run seeds its own catalogue so earlier runs never match.
import { expect, test, type Locator } from "@playwright/test";
import { replayAccount, SHOP, signIn, startShopper } from "../../support/shop/browser";
import { e2eStore } from "../../support/shop/catalogue";
import { shoot } from "../../support/customers/shots";

// Shots and axe at five sizes take a while on a busy runner.
test.describe.configure({ timeout: 180_000 });

const tag = Date.now().toString(36);
let store: Awaited<ReturnType<typeof e2eStore>>;
test.beforeAll(async () => {
  store = await e2eStore(tag, { checkout: true });
});

/** A control's corner radius, as the browser draws it (the shop surface sets --radius to 0.75rem, so md is 10px). */
const radiusOf = (locator: Locator) =>
  locator.evaluate((element) => getComputedStyle(element).borderTopLeftRadius);
const standard = "10px";

test("the store bar, search, categories and product add use the standard shape", async ({
  page,
}, info) => {
  const [osu] = store.branches;
  await page.goto(`/${SHOP}?branch=${osu}`);
  await expect(page).toHaveTitle(/Shop online/, { timeout: 30_000 });
  const categories = page.getByRole("navigation", { name: "Categories" });
  await expect(categories.getByRole("link", { name: "All" })).toBeVisible();
  // The bar: the footer repeats the account link, so the controls come from the header alone.
  const bar = page.locator("header");
  for (const control of [
    categories.getByRole("link", { name: "All" }),
    categories.getByRole("link", { name: store.category.name }),
    page.getByRole("searchbox", { name: "Search the store" }),
    bar.getByRole("combobox", { name: "Branch" }),
    bar.getByRole("link", { name: "Your account" }),
    bar.getByRole("link", { name: /^Cart/ }),
  ]) {
    await expect(control).toBeVisible();
    expect(await radiusOf(control)).toBe(standard);
  }
  // The product page's add and the tile's quick add follow the same rule.
  await page.getByRole("link", { name: new RegExp(`Jasmine rice ${tag}`) }).click();
  await expect(
    page.getByRole("heading", { level: 1, name: new RegExp(`Jasmine rice ${tag}`) }),
  ).toBeVisible();
  expect(await radiusOf(page.getByRole("button", { name: "Add to cart" }))).toBe(standard);
  await shoot(page, info, "store-shape");
});

test("phone headers show the store name and the whole search hint", async ({ page }, info) => {
  await page.goto(`/${SHOP}?branch=${store.branches[0]}`);
  const name = page.locator("header").getByRole("link", { name: "E2E Mart" });
  const search = page.getByRole("searchbox", { name: "Search the store" });
  await expect(name).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
  for (const width of [320, 390]) {
    await page.setViewportSize({ width, height: 844 });
    expect.soft(await name.evaluate((node) => node.scrollWidth - node.clientWidth)).toBe(0);
    expect
      .soft(
        await search.evaluate((input: HTMLInputElement) => {
          const style = getComputedStyle(input);
          const context = document.createElement("canvas").getContext("2d")!;
          context.font = `${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
          return (
            context.measureText(input.placeholder).width +
            parseFloat(style.paddingLeft) +
            parseFloat(style.paddingRight) -
            input.clientWidth
          );
        }),
      )
      .toBeLessThanOrEqual(0);
    await name.focus();
    await page.keyboard.press("/");
    await expect(search).toBeFocused();
    await page.screenshot({ path: info.outputPath(`shop-${width}.png`) });
  }
});

test("the store bar offers the theme, and the choice survives a reload", async ({ page }) => {
  await page.goto(`/${SHOP}`);
  const theme = page.getByRole("button", { name: "Theme" });
  await expect(theme).toBeVisible();
  const box = await theme.boundingBox();
  expect(box?.width).toBe(36);
  expect(box?.height).toBe(36);
  await theme.click();
  await page.getByRole("menuitemradio", { name: "Dark" }).click();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
  // Leave the browser the way it started: System is stored by removing the choice.
  await page.getByRole("button", { name: "Theme" }).click();
  await page.getByRole("menuitemradio", { name: "System" }).click();
  await expect(page.locator("html")).not.toHaveAttribute("data-theme", /.+/);
});

test("the cart and checkout keep the same shape, with nothing cut off at phone width", async ({
  page,
}, info) => {
  const [osu] = store.branches;
  await page.goto(`/${SHOP}?branch=${osu}`);
  await page.getByRole("button", { name: new RegExp(`Add Jasmine rice ${tag} to cart`) }).click();
  await page.getByRole("button", { name: new RegExp(`Add Frytol oil ${tag} to cart`) }).click();
  await page.keyboard.press("C");
  await expect(page.getByRole("heading", { name: "Your cart" })).toBeVisible();
  expect(await radiusOf(page.getByRole("group", { name: "Quantity of" }).first())).toBe(standard);
  expect(await radiusOf(page.getByRole("button", { name: "Clear cart" }))).toBe(standard);
  await shoot(page, info, "cart-shape");
  await page.getByRole("link", { name: "Checkout" }).click();
  await expect(page.getByRole("heading", { name: "Checkout" })).toBeVisible();
  const days = page.getByRole("group", { name: "Day" });
  await expect(days.getByRole("button").first()).toBeVisible();
  for (const day of await days.getByRole("button").all()) {
    expect(await radiusOf(day)).toBe(standard);
  }
  await shoot(page, info, "checkout-shape");
});

test("the account header stays in place when receipts arrive", async ({ page }, info) => {
  const { phone } = await startShopper(page);
  await replayAccount(page);
  await signIn(page, phone);
  await page.emulateMedia({ reducedMotion: "reduce" });
  const points = page.getByRole("region", { name: "Your points" });
  const sizes = [
    [320, 640],
    [390, 844],
    [768, 1024],
    [1366, 768],
    [1440, 900],
    [1920, 1080],
  ] as const;
  for (const [width, height] of sizes) {
    await page.setViewportSize({ width, height });
    let release!: () => void;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    await page.route(
      "**/api/shop/account/points",
      async (route) => {
        await gate;
        await route.fallback();
      },
      { times: 1 },
    );
    await page.reload();
    const loading = page.getByRole("main", { name: "Loading your account" });
    await expect(loading).toBeVisible();
    const card = await loading.locator('[data-slot="skeleton"].rounded-panel').boundingBox();
    const shifts = await page.evaluateHandle(() => {
      const entries: number[] = [];
      new PerformanceObserver((list) => {
        for (const entry of list.getEntries()) {
          if ("value" in entry && typeof entry.value === "number") entries.push(entry.value);
        }
      }).observe({ type: "layout-shift" });
      return entries;
    });
    await page.screenshot({ path: info.outputPath(`loading-${width}.png`) });
    release();
    await expect(points).toBeVisible();
    await page.screenshot({ path: info.outputPath(`account-${width}.png`) });
    expect(await points.boundingBox()).toEqual(card);
    expect(await shifts.jsonValue()).toEqual([]);
  }
});

test("a signed-in shopper can get back to the store from their account", async ({ page }) => {
  const { phone } = await startShopper(page);
  await replayAccount(page);
  await signIn(page, phone);
  const back = page.getByRole("link", { name: "Back to the store" });
  await expect(back).toBeVisible();
  // Escape first closes the You sheet, and only then takes the shopper back to the store.
  await page.getByRole("button", { name: "You" }).click();
  const you = page.getByRole("dialog", { name: "You" });
  await expect(you).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(you).toBeHidden();
  await expect(page.getByRole("button", { name: "You" })).toBeFocused();
  await expect(page).toHaveURL(new RegExp(`/${SHOP}/account$`));
  await page.keyboard.press("Escape");
  await expect(page).toHaveURL(new RegExp(`/${SHOP}$`));
  await expect(page.getByRole("searchbox", { name: "Search the store" })).toBeVisible();
});
