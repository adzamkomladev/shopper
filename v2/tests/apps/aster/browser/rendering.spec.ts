import { expect, test } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })

test('the landing page links shoppers to a warmed shop without JavaScript', async ({ browser, baseURL, request }) => {
  const page = await browser.newPage({ baseURL, javaScriptEnabled: false })
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'Shop online with Shopper' })).toBeVisible()
  // A previous anonymous visit triggers render-behind for the shop.
  await expect.poll(async () => (await request.get('/shop/makola')).text()).toContain('All products</h1>')
  await page.getByRole('link', { name: 'Makola Fresh Market' }).click()
  await expect(page).toHaveURL(/\/shop\/makola$/)
  await expect(page.getByRole('heading', { name: 'All products' })).toBeVisible()
  await page.close()
})

test('the first storefront response contains the catalogue without JavaScript', async ({ browser, baseURL }) => {
  const page = await browser.newPage({ baseURL, javaScriptEnabled: false })
  await page.goto('/shop/makola?q=Milo')
  await expect(page.getByRole('heading', { name: /Results for.*Milo/ })).toBeVisible()
  await expect(page.getByText('Milo tin 400 g').first()).toBeVisible()
  await page.getByRole('searchbox').fill('rice')
  await page.getByRole('button', { name: 'Search', exact: true }).click()
  await expect(page).toHaveURL(/\?q=rice$/)
  await page.close()
})

test('search updates the catalogue through an Inertia visit', async ({ page }) => {
  await page.goto('/shop/makola')
  // The SSR input is visible before React attaches the search shortcut.
  await expect(async () => {
    await page.keyboard.press('/')
    await expect(page.getByRole('searchbox')).toBeFocused({ timeout: 500 })
  }).toPass({ timeout: 5000 })
  await page.getByRole('searchbox').fill('Milo')
  const visit = page.waitForRequest(request => request.url().includes('q=Milo'))
  await page.getByRole('button', { name: 'Search', exact: true }).click()
  expect((await visit).headers()['x-inertia']).toBe('true')
  await expect(page.getByRole('heading', { name: /Results for.*Milo/ })).toBeVisible()
})

test('staff and platform pages stay off the marketplace', async ({ request }) => {
  for (const path of ['/sign-in', '/manage', '/platform']) {
    const response = await request.get(path, { maxRedirects: 0 })
    expect(response.status(), path).toBe(404)
  }
})

test('a missing shop sends shoppers back to the marketplace', async ({ page }) => {
  const response = await page.goto('/shop/no-such-shop')
  expect(response?.status()).toBe(404)
  await expect(page.getByRole('link', { name: 'Back to Shopper' })).toHaveAttribute('href', '/')
})
