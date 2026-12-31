import { inspect } from '../../../support/viewport'
import { expect, test } from '@playwright/test'

test.use({ baseURL: 'http://127.0.0.1:5180' })

test('a guest orders from the storefront, reloads the private receipt and cancels', async ({ browser, page }) => {
  await page.goto('/shop/makola')

  const search = page.getByRole('searchbox')
  await expect(search).toBeVisible()
  if (process.env.SHOPPER_SHOTS) await inspect(page, 'storefront')
  await page.keyboard.press('/')
  await expect(search).toBeFocused()
  await search.fill('Milo')
  await search.press('Enter')
  await page.waitForURL(/q=Milo/)
  await page.getByRole('button', { name: /Add Milo tin 400 g/ }).click()
  await expect(page.getByText('Milo tin 400 g is in the basket')).toBeAttached()
  await page.getByRole('link', { name: /Basket/ }).click()
  await page.getByRole('link', { name: 'Checkout' }).click()
  await page.getByLabel('Your name').fill('Esi')
  if (process.env.SHOPPER_SHOTS) await inspect(page, 'delivery')
  await page.getByLabel('Phone', { exact: true }).fill('0244000456')
  await page.getByRole('button', { name: 'Place order' }).click()
  await expect(page.getByRole('heading', { name: 'Order placed' })).toBeVisible()
  await page.reload()
  await expect(page.getByText('For Esi')).toBeVisible()
  if (process.env.SHOPPER_SHOTS) await inspect(page, 'placed')
  const other = await browser.newPage()
  const privateLink = new URL(page.url())
  privateLink.search = ''
  expect((await other.goto(privateLink.href))?.status()).toBe(404)
  await other.close()
  await page.getByRole('button', { name: 'Cancel order' }).click()
  await page.getByRole('button', { name: 'Press again to cancel it' }).click()
  await expect(page.getByRole('heading', { name: 'Cancelled' })).toBeVisible()
  await expect(page.getByText('Sign out')).toHaveCount(0)
})
