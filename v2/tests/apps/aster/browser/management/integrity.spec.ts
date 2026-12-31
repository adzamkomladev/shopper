import { expect, test } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })

test('verify all reports the number of checked audit entries and streams', async ({ page }) => {
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill('ama@makola.test')
  await page.getByLabel('Password').fill('makola-owner')
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => !url.pathname.includes('sign-in'))
  await page.goto('/manage?section=integrity')
  await page.getByRole('button', { name: /verify/i }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('button', { name: /verify/i }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('status')).toContainText(/verified \d+ entries across \d+ audit streams/i)
})
