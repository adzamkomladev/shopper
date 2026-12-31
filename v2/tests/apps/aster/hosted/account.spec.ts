import { completeChallenge } from '../../../support/challenge'
import { inspect } from '../../../support/viewport'
import { expect, test } from '@playwright/test'
import { readFile } from 'node:fs/promises'

// The integration host owns a disposable shop, mail server, payment provider and signing key.
test.use({ baseURL: process.env.SHOPPER_STOREFRONT })

test('a returning shopper finds a purchase and uses their address for a new mobile money order', async ({
  page,
  request,
}) => {
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  await completeChallenge(page)
  await page.goto('/shop/makola')
  await page.getByRole('link', { name: 'My account' }).click()
  await page.getByLabel('Phone number').fill('0241234567')
  await expect(page.getByText('Check complete')).toBeVisible()
  await page.getByRole('button', { name: 'Text my code' }).click()
  const sms = async () =>
    (
      await request.get(`${process.env.SHOPPER_PROVIDER}texts`, {
        headers: { Authorization: `Bearer ${process.env.SHOPPER_TEST_KEY}` },
      })
    ).text()
  await expect.poll(sms).toContain('sign-in code')
  await page.getByLabel('Sign-in code').fill((await sms()).slice(0, 6))
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByLabel('Your name').fill('Kojo')
  await page.getByRole('button', { name: 'Save profile' }).click()
  await expect(page.getByText('Profile saved.')).toBeVisible()
  await page.getByRole('button', { name: 'Add address' }).click()
  await page.getByLabel('Address name').fill('Home')
  await page.getByLabel('Street or house').fill('22 Palm Road')
  await page.getByLabel('Area').fill('Osu')
  await page.getByLabel('Town or city').fill('Accra')
  await page.getByRole('button', { name: 'Save address' }).click()
  await expect(page.getByText(/22 Palm Road/)).toBeVisible()
  await expect(page.getByRole('button', { name: 'Edit Home' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Remove Home' })).toBeVisible()
  await inspect(page, 'account')
  await page
    .getByRole('link', { name: /View receipt/ })
    .first()
    .click()
  await expect(page.getByText(/Milo tin/)).toBeVisible()
  await expect(page.getByRole('link', { name: 'Download receipt' })).toBeVisible()
  await expect(page.getByRole('img', { name: /Scan to verify/ })).toBeVisible()
  await expect(page.getByText('E-VAT SDC-TEST-01 #1')).toBeVisible()
  await inspect(page, 'signed')
  const download = page.waitForEvent('download')
  await page.getByRole('link', { name: 'Download receipt' }).click()
  const file = await download
  expect(await readFile(await file.path(), 'ascii')).toContain('SIG1')
  if (process.env.SHOPPER_SHOTS) await file.saveAs(`${process.env.SHOPPER_SHOTS}/signed.pdf`)
  await page.goto('/shop/makola?q=Milo')
  await page.getByRole('button', { name: /Add Milo tin 400 g/ }).click()
  await expect(page.getByText('Milo tin 400 g is in the basket')).toBeAttached()
  await page.getByRole('link', { name: /Basket/ }).click()
  await page.getByRole('link', { name: 'Checkout' }).click()
  await expect(page.getByLabel('Your name')).toHaveValue('Kojo')
  await page.getByText('Have it delivered').click()
  await expect(page.locator('input[value="22 Palm Road"]')).toBeVisible()
  await page.getByRole('button', { name: 'Place order' }).click()
  await page.getByRole('button', { name: 'Continue to payment' }).click()
  await expect(page.getByRole('link', { name: 'Pay with Paystack' })).toBeVisible()
  await inspect(page, 'card')
  await page.getByRole('button', { name: 'Change payment' }).click()
  await page.getByText('Mobile money', { exact: true }).click()
  await page.getByLabel('Mobile money number').fill('024 999 0021')
  await inspect(page, 'wallet')
  await page.getByRole('button', { name: 'Continue to payment' }).click()
  await page.getByLabel('Code from your mobile network').fill('501238', { timeout: 15000 })
  await expect(page.getByRole('button', { name: 'Change payment' })).toBeVisible()
  await page.getByRole('button', { name: 'Cancel order' }).click()
  await expect(page.getByText(/Do not approve/)).toBeVisible()
  await inspect(page, 'otp')
  await page.getByRole('button', { name: 'Confirm code' }).click()
  await expect(page.getByRole('heading', { name: 'Paid' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Download receipt' })).toBeVisible()
  await inspect(page, 'order')
  expect(errors).toEqual([])
})
