import { expect, test } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })

// The demo manager is assigned one branch in the isolated test database and retains customer.manage.
test('a branch-limited manager can take payments but cannot change shop-wide customer settings', async ({ page }) => {
  test.skip(process.env.SHOPPER_BRANCH_MANAGER_FIXTURE !== '1', 'Requires an isolated demo shop with Yaw restricted to one branch.')
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill('yaw@makola.test')
  await page.getByLabel('Password').fill('makola-manager')
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => !url.pathname.includes('sign-in'))
  await page.goto('/customers')
  await expect(page.getByRole('button', { name: 'Points', exact: true })).toHaveCount(0)
  await page.getByRole('button', { name: /Auntie Esi Chop Bar/ }).click()
  await expect(page.getByRole('button', { name: 'Credit limit', exact: true })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /^(Archive|Bring back)$/ })).toHaveCount(0)
  await expect(page.getByRole('link', { name: 'Statement links' })).toHaveCount(0)
  await page.getByRole('button', { name: 'Take a payment' }).click()
  await expect(page.getByLabel('Amount, GH₵', { exact: true })).toBeVisible()
})
