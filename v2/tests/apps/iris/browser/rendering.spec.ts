import { expect, test } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_IRIS_URL ?? 'http://127.0.0.1:5181' })

test('staff sign-in renders in the browser', async ({ page }) => {
  const response = await page.goto('/sign-in')
  expect(await response?.text()).toContain('<div id="app"></div>')
  await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible()
})
