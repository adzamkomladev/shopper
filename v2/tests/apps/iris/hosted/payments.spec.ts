import { inspect } from '../../../support/viewport'
import { expect, test, type Page } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_HOSTED })

async function signIn(page: Page, email: string, password: string) {
  await page.goto('/sign-in')
  await page.getByLabel('Shop code').fill('makola')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(password)
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => !url.pathname.includes('sign-in'))
}

test('an owner opens and refreshes the payments list by keyboard at every width', async ({ page }) => {
  await page.setViewportSize({ width: 1024, height: 768 })
  await signIn(page, 'ama@makola.test', 'makola-owner')
  await page.goto('/products')
  await expect(page.getByRole('link', { name: 'Payments', exact: true })).toBeVisible()
  await page.keyboard.press('Alt+y')
  await expect(page).toHaveURL(/\/manage\/payments$/)
  await expect(page.getByRole('heading', { level: 1, name: 'Payments to check' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Payments', exact: true })).toHaveAttribute('aria-current', 'page')

  const card = page.getByRole('article').filter({ hasText: 'Order 9001' })
  await expect(card).toContainText('Refund by hand')
  await expect(card).toContainText('Look up the payment reference in Hubtel.')
  await expect(page.getByText('RAW-REASON')).toHaveCount(0)
  await expect(page.getByRole('button', { name: /retry|send refund/i })).toHaveCount(0)

  await inspect(page, 'payments')
  for (const width of [1280, 1024, 768, 360]) {
    await page.setViewportSize({ width, height: 768 })
    const spill = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
    expect(spill, `sideways scroll at ${width}`).toBe(0)
    await expect(page.getByRole('button', { name: 'Sign out' })).toBeInViewport({ ratio: 1 })
  }

  const refresh = page.getByRole('button', { name: /Refresh/ })
  const held = Promise.withResolvers<void>()
  let refreshes = 0
  await page.route('**/manage/payments*', async (route) => {
    refreshes++
    await held.promise
    await route.continue()
  })
  const reloaded = page.waitForResponse((answer) => answer.url().includes('/manage/payments'))
  await page.keyboard.press('F8')
  await expect(refresh).toBeDisabled()
  await page.keyboard.press('F8')
  held.resolve()
  expect((await reloaded).status()).toBe(200)
  await expect(refresh).toBeEnabled()
  expect(refreshes).toBe(1)
  await page.unroute('**/manage/payments*')
  await page.route('**/manage/payments*', (route) => route.abort())
  await page.keyboard.press('F8')
  await expect(page.getByRole('alert')).toContainText('could not be refreshed')
  await expect(card).toBeVisible()
  await page.unroute('**/manage/payments*')
  const other = page.getByRole('article').filter({ hasText: 'Order 9002' })
  for (const row of [card, other]) {
    await row.getByText('Hubtel refund reference', { exact: true }).click()
    await expect(row.locator('input')).toBeFocused()
  }
  await card.getByLabel('Hubtel refund reference').fill('HUB-12345')
  await card.getByRole('button', { name: 'Record completed refund' }).click()
  await expect(card).toHaveCount(0)
  await expect(other).toBeVisible()
  await other.getByLabel('Hubtel refund reference').fill('HUB-67890')
  await other.getByRole('button', { name: 'Record completed refund' }).click()
  await expect(page.getByRole('heading', { name: 'No payments to check' })).toBeVisible()
})

test('a cashier is not offered the payments list and cannot open it', async ({ page }) => {
  await signIn(page, 'efua@makola.test', 'makola-cashier')
  await expect(page.getByRole('link', { name: 'Payments', exact: true })).toHaveCount(0)
  const answer = await page.goto('/manage/payments')
  expect(answer?.status()).toBe(403)
})
