import { expect, test } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_HOSTED })

for (const [label, expected] of [
  ['TRAY-6', '6'],
  ['milo-400', '1'],
] as const) {
  test('the exact label wins over name and SKU prefixes for ' + label, async ({ page }) => {
    await page.goto('/sign-in')
    await page.getByLabel('Shop code').fill('makola')
    await page.getByLabel('Email').fill('ama@makola.test')
    await page.getByLabel('Password').fill('makola-owner')
    await page.keyboard.press('Enter')
    await page.waitForURL((url) => !url.pathname.includes('sign-in'))
    await page.goto('/checkout')
    await page.getByLabel('Name', { exact: true }).fill('Packs ' + label)
    await page.keyboard.press('Enter')
    const scan = page.getByRole('combobox')
    await scan.fill(label)
    await scan.press('Enter')
    await expect(page.getByLabel('Quantity of Milo tin 400 g')).toHaveValue(expected)
  })
}
