import { expect, test } from '@playwright/test'

test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })

test('a stale price draft is retained for review and cannot overwrite a newer price', async ({ browser, page }) => {
  const other = await browser.newPage({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })
  for (const client of [page, other]) {
    await client.goto('/sign-in')
    await client.getByLabel('Email').fill('ama@makola.test')
    await client.getByLabel('Password').fill('makola-owner')
    await client.keyboard.press('Enter')
    await client.waitForURL((url) => !url.pathname.includes('sign-in'))
  }
  const suffix = Date.now().toString()
  const name = `Price draft ${suffix}`
  const sku = `PRICE-${suffix}`
  await page.goto('/manage?section=catalogue')
  await page.getByRole('button', { name: 'Add product' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByLabel('SKU').fill(sku)
  await dialog.getByLabel('Product name').fill(name)
  await dialog.getByLabel('Selling price').fill('12.50')
  await dialog.getByRole('button', { name: 'Add product' }).click()
  await expect(dialog).toBeHidden()
  for (const client of [page, other]) {
    await client.goto(`/products?search=${sku}`)
    await client.getByRole('button', { name: new RegExp(name) }).click()
  }
  await page.getByLabel('New price, GH₵').fill('15.00')
  await page.getByLabel('Reason').fill('First draft')
  await other.getByLabel('New price, GH₵').fill('14.00')
  await other.getByLabel('Reason').fill('Newer price')
  await other.getByRole('button', { name: /Change to 14.00/ }).click()
  await expect(other.getByRole('status')).toContainText('Saved')
  const save = page.getByRole('button', { name: /Change to 15.00/ })
  if (await save.isEnabled()) await save.click()
  await expect(page.getByRole('alert')).toContainText(/changed|review/i)
  await expect(page.getByLabel('New price, GH₵')).toHaveValue('15.00')
  await expect(save).toBeDisabled()
  await page.getByRole('button', { name: 'Keep my entry and review it' }).click()
  await expect(page.getByLabel('New price, GH₵')).toHaveValue('15.00')
  await expect(save).toBeEnabled()
  await other.reload()
  await other.getByRole('button', { name: new RegExp(name) }).click()
  await expect(other.getByText('14.00', { exact: true }).first()).toBeVisible()
  await other.close()
})
