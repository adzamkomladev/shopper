import { expect, type Page } from '@playwright/test'

/** Take evidence on the live page without reloading or replacing the cashier's basket. */
export async function inspect(page: Page, name: string) {
  const size = page.viewportSize()
  for (const [width, height] of [
    [1920, 1080],
    [1440, 900],
    [1366, 768],
    [768, 1024],
    [390, 844],
  ]) {
    await page.setViewportSize({ width, height })
    await page.evaluate(async () => {
      await document.fonts.ready
      await new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => resolve())))
    })
    expect(await page.evaluate(() => document.documentElement.scrollWidth), name).toBeLessThanOrEqual(width)
    if (process.env.SHOPPER_SHOTS) {
      await page.screenshot({
        path: `${process.env.SHOPPER_SHOTS}/${name}-${width}.png`,
        fullPage: true,
        animations: 'disabled',
      })
      const small = await page.evaluate(() =>
        Array.from(document.querySelectorAll('button,a,input:not([type=hidden]),select,summary,textarea')).flatMap((element) => {
          const target =
            element instanceof HTMLInputElement && ['radio', 'checkbox'].includes(element.type)
              ? (element.labels?.[0] ?? element)
              : element
          const rect = target.getBoundingClientRect()
          if (rect.height === 0 || rect.width === 0 || (rect.height >= 44 && rect.width >= 44)) return []
          return [
            [
              element.getAttribute('aria-label') || element.textContent?.trim().slice(0, 40) || element.id,
              rect.width,
              rect.height,
            ],
          ]
        }),
      )
      expect(small, name + ' targets at ' + width).toEqual([])
    }
  }
  if (size) await page.setViewportSize(size)
}
