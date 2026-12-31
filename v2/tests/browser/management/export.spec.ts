import { expect, test } from '@playwright/test'
import { execFile } from 'node:child_process'
import { promisify } from 'node:util'
import { resolve } from 'node:path'

const run = promisify(execFile)
test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180' })

test('an owner downloads a signed archive that the v1 verifier accepts', async ({ page }) => {
  test.setTimeout(60000)
  await page.goto('/sign-in')
  await page.getByLabel('Email').fill('ama@makola.test')
  await page.getByLabel('Password').fill('makola-owner')
  await page.keyboard.press('Enter')
  await page.waitForURL((url) => !url.pathname.includes('sign-in'))
  await page.goto('/manage?section=exports')
  await page.getByRole('button', { name: 'Start inventory' }).click()
  await page.getByRole('dialog').getByRole('button', { name: 'Start inventory' }).click()
  await expect(page.getByRole('dialog')).toBeHidden()
  await expect.poll(async () => {
    await page.goto('/manage?section=exports')
    return page.getByRole('link', { name: 'Download archive' }).count()
  }, { timeout: 30000 }).toBeGreaterThan(0)
  const path = '**/manage/exports/*'
  await page.route(path, route => route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'This archive exceeds 64 MiB. Use the transfer service for a larger shop.', code: 'CONFLICT' }) }))
  await page.getByRole('link', { name: 'Download archive' }).first().click()
  await expect(page.getByRole('alert')).toContainText('This archive exceeds 64 MiB. Use the transfer service for a larger shop.')
  await page.unroute(path)
  const download = page.waitForEvent('download')
  await page.getByRole('link', { name: 'Download archive' }).first().click()
  const file = await download
  expect(file.suggestedFilename()).toMatch(/\.shopper$/)
  const saved = await file.path()
  expect(saved).not.toBeNull()
  await run('vpx', [resolve(process.cwd(), '../tests/support/migration/verifyv2.ts'), saved!])
})
