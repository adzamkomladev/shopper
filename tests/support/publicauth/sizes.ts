import { expect, type Page, type TestInfo } from "@playwright/test";
import { expectNoSeriousAxe } from "../e2e";
import { SIZES } from "./flow";

export async function inspectSignup(page: Page, info: TestInfo, name: string) {
  for (const [width, height] of [[1920, 1080], [768, 1024], ...SIZES] as const) {
    await page.setViewportSize({ width, height });
    await page.evaluate(() => document.fonts.ready);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      width,
    );
    await expectNoSeriousAxe(page);
    await page.screenshot({
      path: info.outputPath(`${name}-${width}.png`),
      fullPage: true,
      animations: "disabled",
    });
  }
}
