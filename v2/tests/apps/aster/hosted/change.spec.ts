import { expect, test } from '@playwright/test'
import { completeChallenge } from '../../../support/challenge'

test.use({ baseURL: process.env.SHOPPER_STOREFRONT })

test('a failed card no longer needs replacing when the shopper submits their new wallet number', async ({ page }) => {
  await completeChallenge(page)
  await page.goto('/shop/makola?q=Milo')
  await page.getByRole('button', { name: /Add Milo tin 400 g/ }).click()
  await expect(page.getByText('Milo tin 400 g is in the basket')).toBeAttached()
  await page.getByRole('link', { name: /Basket/ }).click()
  await page.getByRole('link', { name: 'Checkout' }).click()
  await page.getByLabel('Your name').fill('Esi')
  await page.getByLabel('Phone', { exact: true }).fill('0244000456')
  await page.getByRole('button', { name: 'Place order' }).click()
  const pay = page.getByRole('button', { name: 'Continue to payment' })
  await pay.click()
  const check = await page.getByRole('link', { name: 'Check payment' }).getAttribute('href')
  await page.getByRole('button', { name: 'Change payment' }).click()
  await page.getByText('Mobile money', { exact: true }).click()
  await page.getByLabel('Mobile money number').fill('024 999 0021')

  // Another tab checks the card while the original tab is editing the wallet.
  expect((await page.request.get(check!)).ok()).toBe(true)
  await expect(page.getByText(/The payment failed/)).toBeVisible({ timeout: 15000 })
  await expect(page.getByRole('button', { name: 'Keep current payment' })).toHaveCount(0)
  await expect(page.getByLabel('Mobile money number')).toHaveValue('024 999 0021')
  await pay.click()
  await expect(page.getByLabel('Code from your mobile network')).toBeVisible()
  await page.setViewportSize({ width: 390, height: 844 })
  const cancel = page.getByRole('button', { name: 'Cancel order' })
  await cancel.scrollIntoViewIfNeeded()
  const at = (await cancel.boundingBox())!
  const press = () => page.mouse.click(at.x + at.width / 2, at.y + at.height / 2)
  await press()
  await expect(page.getByText(/Do not approve/)).toBeVisible()
  await expect.soft(page.getByRole('link', { name: 'Check payment' })).toHaveCount(1, { timeout: 1000 })
  await press()
  await expect(page.getByRole('heading', { name: 'Cancelled' })).toBeVisible()
})

test('a lost sign-in response renews the single-use check before another submission', async ({ page }) => {
  await completeChallenge(page)
  await page.goto('/shop/makola/signin')
  await page.getByLabel('Phone number').fill('0241230077')
  await expect(page.getByText('Check complete')).toBeVisible()
  await page.route(
    '**/shop/makola/signin',
    async (route) => {
      await route.fetch({ maxRedirects: 0 })
      await route.abort()
    },
    { times: 1 },
  )
  await page.getByRole('button', { name: 'Text my code' }).click()
  await expect(page.getByText('Check complete')).toHaveAttribute('data-check', '2')
})
