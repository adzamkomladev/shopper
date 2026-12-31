import { expect, test } from '@playwright/test'

test.skip(!process.env.SHOPPER_REFUND_ID || !process.env.SHOPPER_PAYMENT_ID, 'Run with the isolated payment fixture')
test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })

test('refund reconciliation identifies its reason and both references without provider failure details', async ({ page }) => {
  await page.goto('/sign-in')
  if (await page.getByLabel('Shop code').isVisible()) await page.getByLabel('Shop code').fill('makola')
  await page.getByLabel('Email').fill('ama@makola.test')
  await page.getByLabel('Password').fill('makola-owner')
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => !url.pathname.includes('sign-in'))
  await page.goto('/manage/payments')
  const refund = page.locator('article').filter({ hasText: 'Order 9001' })
  await expect(refund).toContainText(/short pick/i)
  await expect(page.locator('article').filter({ hasText: 'Order 9002' })).toContainText(/cancelled/i)
  await expect(refund).toContainText('REFUND-RECEIPT-9001')
  await expect(refund).toContainText('PAYMENT-RECEIPT-9001')
  await expect(refund).toContainText(process.env.SHOPPER_REFUND_ID!)
  await expect(refund).toContainText(process.env.SHOPPER_PAYMENT_ID!)
  await expect(refund).not.toContainText('RAW-REASON')
})
