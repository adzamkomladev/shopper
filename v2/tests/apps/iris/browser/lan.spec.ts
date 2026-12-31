import { inspect } from '../../../support/viewport'
import { expect, test, type Page } from '@playwright/test'

test.use({ baseURL: 'http://127.0.0.1:5180' })

test.beforeEach(async ({ context, page }) => {
  await context.route('**/*', (route) =>
    new URL(route.request().url()).origin === 'http://127.0.0.1:5180' ? route.continue() : route.abort(),
  )
  await page.goto('/sign-in')
  await page.getByLabel(/email/i).fill('ama@makola.test')
  await page.getByLabel(/password/i).fill('makola-owner')
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => !url.pathname.includes('sign-in'))
  await page.goto('/checkout')
  await page.getByLabel('Name', { exact: true }).fill('LAN counter')
  await page.keyboard.press('Enter')
  await expect(page.getByRole('combobox')).toBeVisible()
  await page.reload()
  const scan = page.getByRole('combobox')
  await scan.fill('6034000120024')
  await scan.press('Enter')
  await page.getByLabel(/Cash received/).fill('100')
})

async function download(page: Page) {
  const saved = page.waitForEvent('download')
  await page.getByRole('link', { name: /Download PDF/ }).click()
  const file = await saved
  expect(file.suggestedFilename()).toMatch(/^receipt-.+\.pdf$/)
  const contents = await (await file.createReadStream()).toArray()
  return Buffer.concat(contents).toString('ascii')
}

test('two tabs on the LAN reach the same sale and its original PDF without internet', async ({ context, page }) => {
  const other = await context.newPage()
  await other.goto('/checkout')
  await other.getByLabel(/Cash received/).fill('100')
  await Promise.all([page.keyboard.press('Enter'), other.keyboard.press('Enter')])
  await expect(page).toHaveURL(/\/sales\//)
  await expect(other).toHaveURL(page.url())
  if (process.env.SHOPPER_SHOTS) await inspect(page, 'receipt')
  const pdf = await download(page)
  expect(pdf).toContain('Milo tin 400 g')
  await other.reload()
  expect(await download(other)).toBe(pdf)
})

test('lost LAN blocks a second charge until the cashier sees the server basket', async ({ page, context }) => {
  await context.setOffline(true)
  await page.keyboard.press('Enter')
  const check = page.getByRole('button', { name: /Check payment/ })
  await expect(check).toBeVisible({ timeout: 3500 })
  if (process.env.SHOPPER_SHOTS) await inspect(page, 'checking')
  await expect(page.getByLabel(/Cash received/)).toBeHidden()
  await page.keyboard.press('F5')
  await expect(check).toBeVisible()
  await context.setOffline(false)
  await check.click()
  await expect(page.getByLabel(/Cash received/)).toBeVisible()
  await expect(page.getByText('Give this change')).toBeHidden()
})

test('lost answer after commit survives reload and resolves the original charge by reference', async ({ page }) => {
  let reference = ''
  let charges = 0
  await page.route('**/checkout/charge', async (route) => {
    charges++
    reference = route.request().postDataJSON().basketId
    const reply = await route.fetch({ maxRedirects: 0 })
    expect(reply.status()).toBeGreaterThanOrEqual(300)
    expect(reply.status()).toBeLessThan(400)
    await route.abort()
  })
  await page.keyboard.press('Enter')
  const check = page.getByRole('button', { name: /Check payment/ })
  await expect(check).toBeVisible({ timeout: 3500 })
  await page.reload()
  await expect(check).toBeVisible()
  await check.click()
  await expect(page).toHaveURL(new RegExp('/sales/' + reference + '$'))
  await expect(page.getByRole('button', { name: /Print/ })).toBeVisible()
  expect(charges).toBe(1)
})

test('the next cashier can recover the register’s interrupted charge without charging again', async ({ page }) => {
  let sale = ''
  await page.route('**/checkout/charge', async (route) => {
    sale = route.request().postDataJSON().basketId
    await route.fetch({ maxRedirects: 0 })
    await route.abort()
  })
  await page.keyboard.press('Enter')
  const check = page.getByRole('button', { name: /Check payment/ })
  await expect(check).toBeVisible()
  await page.getByRole('button', { name: /Sign out/ }).click()
  await page.getByLabel(/email/i).fill('efua@makola.test')
  await page.getByLabel(/password/i).fill('makola-cashier')
  await page.keyboard.press('Enter')
  await check.click()
  await expect(page).toHaveURL(new RegExp('/sales/' + sale + '$'))
})
