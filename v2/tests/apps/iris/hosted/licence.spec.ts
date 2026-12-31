import { inspect } from '../../../support/viewport'
import { expect, test } from '@playwright/test'
import { readFile } from 'node:fs/promises'

test.use({ baseURL: process.env.SHOPPER_HOSTED })

test('a box owner follows the emailed link and stores a licence after confirmed payment', async ({ page, request }) => {
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  await page.goto('/signup?offer=box')
  await expect(page.getByText(/Buy a licence after verifying/)).toBeVisible()
  await page.goto('/signup')
  await page.getByText('Box', { exact: true }).click()
  await page.getByLabel('Your name').fill('Naa Ansa')
  await page.getByLabel('Email').fill('naa@shop.test')
  await page.getByLabel('Shop name').fill('Naa’s Family Market')
  await page.getByLabel('Shop code').fill('family')
  await inspect(page, 'signup')
  await page.getByRole('button', { name: 'Send verification link' }).click()
  await expect(page.getByText('Check your email')).toBeVisible()
  expect(await page.content()).not.toContain('token=')
  const inbox = async () =>
    (
      await request.get(`${process.env.SHOPPER_PROVIDER}inbox`, {
        headers: { Authorization: `Bearer ${process.env.SHOPPER_TEST_KEY}` },
      })
    ).text()
  await expect.poll(inbox).toContain('/signup/')
  const link = (await inbox()).split('\n').find((line) => line.startsWith(process.env.SHOPPER_HOSTED!))
  await page.goto(link!)
  await page.getByLabel('Choose a password').fill('fresh-test-password')
  await page.getByRole('button', { name: 'Create my shop' }).click()
  await expect(page.getByText('Box licence')).toBeVisible()
  await page.getByText('Three years').click()
  await page.getByLabel('Extra registers').fill('2')
  await page.getByRole('button', { name: 'Review total' }).click()
  await expect(page.getByRole('link', { name: 'Pay with Paystack' })).toBeVisible()
  await inspect(page, 'billing')
  const url = await page.getByRole('link', { name: 'Check payment' }).getAttribute('href')
  await page.route('https://checkout.paystack.com/**', async (route) => {
    await route.fulfill({ status: 302, headers: { Location: new URL(url!, process.env.SHOPPER_HOSTED).href } })
  })
  await page.getByRole('link', { name: 'Pay with Paystack' }).click()
  const code = Buffer.from(JSON.stringify({ machine: 'a'.repeat(64), key: 'A'.repeat(43) })).toString('base64url')
  await page.getByLabel('Box request code').fill(code)
  await page.getByRole('button', { name: 'Activate this box' }).click()
  const download = page.waitForEvent('download')
  await page.getByRole('link', { name: 'Download licence' }).click()
  const file = JSON.parse(await readFile(await (await download).path(), 'utf8'))
  expect(file).toMatchObject({ format: 'lic/1', machine: 'a'.repeat(64), terminals: 7 })
  expect(file.signature).toBeTruthy()
  expect(await page.content()).not.toContain('R-136')
  expect(errors).toEqual([])
})
