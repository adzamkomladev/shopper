import { expect, test } from '@playwright/test'

test.skip(process.env.SHOPPER_IDENTITY_UI !== '1' || !process.env.SHOPPER_PROVIDER || !process.env.SHOPPER_TEST_KEY, 'Run through ManagementIdentityBrowserTests with its private fake provider')

test.use({ baseURL: process.env.SHOPPER_WEB_URL || 'http://127.0.0.1:5180', trace: 'off', screenshot: 'off', video: 'off' })

test('owner verifies a customer after a wrong code and records a scoped credit decision', async ({ page, request }) => {
  // The fake provider is loopback-only and retains texts in memory. Never print its contents.
  let stage = 'sign in'
  const attempts: string[] = []
  page.on('request', (sent) => {
    if (sent.method() !== 'POST' || new URL(sent.url()).pathname !== '/manage') return
    const data = sent.postDataJSON()
    if (data?.section === 'kyc' && data.action === 'verify') attempts.push(data.requestId)
  })
  try {
    await page.goto('/sign-in')
    if (await page.getByLabel('Shop code').isVisible()) await page.getByLabel('Shop code').fill('makola')
    await page.getByLabel('Email').fill('ama@makola.test')
    await page.getByLabel('Password').fill('makola-owner')
    await page.keyboard.press('Enter')
    await page.waitForURL((url) => !url.pathname.includes('sign-in'))
    stage = 'start credit check'
    await page.goto('/manage?section=customers&search=Kofi')
    const customer = page.locator('li').filter({ hasText: 'Kofi Asare' })
    await customer.getByRole('button', { name: 'Start credit check' }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('Requested credit limit').fill('42.00')
    await dialog.getByRole('button', { name: 'Start credit check' }).click()
    await dialog.getByRole('button', { name: 'Confirm: Start credit check' }).click()
    await expect(dialog).toBeHidden()
    stage = 'wait for fake SMS'
    let code = ''
    await expect.poll(async () => {
      const inbox: { count: number; message: string } = await (await request.get(`${process.env.SHOPPER_PROVIDER}/texts`, { headers: { Authorization: `Bearer ${process.env.SHOPPER_TEST_KEY}` } })).json()
      code = inbox.message.match(/\b\d{6}\b/)?.[0] || ''
      return code.length
    }, { timeout: 30000 }).toBe(6)
    stage = 'check code'
    await page.goto('/manage?section=kyc&search=Kofi')
    const row = page.locator('li').filter({ hasText: 'Kofi Asare' })
    await expect(row.getByRole('button', { name: 'Check code' })).toBeVisible({ timeout: 30000 })
    await expect(row).not.toContainText(code)
    await row.getByRole('button', { name: 'Check code' }).click()
    await dialog.getByLabel('Six-digit code').fill(code === '000000' ? '000001' : '000000')
    await dialog.getByRole('button', { name: 'Check code' }).click()
    await expect(dialog.getByRole('alert')).toBeVisible()
    await dialog.getByLabel('Six-digit code').fill(code)
    await dialog.getByRole('button', { name: 'Check code' }).click()
    await expect(dialog).toBeHidden()
    stage = 'check request identity after a definitive wrong-code response'
    expect(attempts).toHaveLength(2)
    expect(attempts[0]).not.toBe(attempts[1])
    stage = 'record document'
    await row.getByRole('button', { name: 'Record identity document' }).click()
    await dialog.getByLabel('Document number').fill('GHA-123456789-0')
    await dialog.getByRole('button', { name: 'Record identity document' }).click()
    await expect(dialog).toBeHidden()
    await expect(row).not.toContainText('GHA-123456789-0')
    stage = 'approve credit'
    await row.getByRole('button', { name: 'Approve request' }).click()
    await dialog.getByLabel('Have you seen the original ID?').selectOption('yes')
    await dialog.getByLabel('Reason (omit personal numbers)').fill('Original inspected')
    await dialog.getByRole('button', { name: 'Approve request' }).click()
    await dialog.getByRole('button', { name: 'Confirm: Approve request' }).click()
    await expect(dialog).toBeHidden()
    await expect(row).toContainText('approved')
    await page.goto('/manage?section=customers&search=Kofi')
    await expect(page.locator('li').filter({ hasText: 'Kofi Asare' })).toContainText('42.00')
  } catch {
    throw new Error(`Identity journey stopped at ${stage}; details suppressed because the form can contain a one-time code.`)
  }
})

test('owner verifies a colleague and grants only the requested role', async ({ page, request }) => {
  let stage = 'sign in'
  try {
    await page.goto('/sign-in')
    if (await page.getByLabel('Shop code').isVisible()) await page.getByLabel('Shop code').fill('makola')
    await page.getByLabel('Email').fill('ama@makola.test')
    await page.getByLabel('Password').fill('makola-owner')
    await page.keyboard.press('Enter')
    await page.waitForURL((url) => !url.pathname.includes('sign-in'))
    const before: { count: number } = await (await request.get(`${process.env.SHOPPER_PROVIDER}/texts`, { headers: { Authorization: `Bearer ${process.env.SHOPPER_TEST_KEY}` } })).json()
    stage = 'start role check'
    await page.goto('/manage?section=staff&search=Efua')
    const member = page.locator('li').filter({ hasText: 'Efua Mensah' })
    await member.getByRole('button', { name: 'Start role check' }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('Colleague’s phone number').fill('0205556677')
    await dialog.getByLabel('Requested role').selectOption({ label: 'admin' })
    await dialog.getByRole('button', { name: 'Start role check' }).click()
    await dialog.getByRole('button', { name: 'Confirm: Start role check' }).click()
    await expect(dialog).toBeHidden()
    stage = 'wait for fake SMS'
    let code = ''
    await expect.poll(async () => {
      const inbox: { count: number; message: string } = await (await request.get(`${process.env.SHOPPER_PROVIDER}/texts`, { headers: { Authorization: `Bearer ${process.env.SHOPPER_TEST_KEY}` } })).json()
      if (inbox.count > before.count) code = inbox.message.match(/\b\d{6}\b/)?.[0] || ''
      return code.length
    }, { timeout: 30000 }).toBe(6)
    stage = 'check code'
    await page.goto('/manage?section=kyc&search=Efua')
    const row = page.locator('li').filter({ hasText: 'Efua Mensah' })
    await expect(row.getByRole('button', { name: 'Check code' })).toBeVisible({ timeout: 30000 })
    await expect(row).not.toContainText(code)
    await row.getByRole('button', { name: 'Check code' }).click()
    await dialog.getByLabel('Six-digit code').fill(code)
    await dialog.getByRole('button', { name: 'Check code' }).click()
    await expect(dialog).toBeHidden()
    stage = 'record document'
    await row.getByRole('button', { name: 'Record identity document' }).click()
    await dialog.getByLabel('Document number').fill('GHA-123456788-9')
    await dialog.getByRole('button', { name: 'Record identity document' }).click()
    await expect(dialog).toBeHidden()
    stage = 'approve role'
    await row.getByRole('button', { name: 'Approve request' }).click()
    await expect(dialog.getByLabel('Approved role').locator('option:checked')).toHaveText('admin')
    await dialog.getByLabel('Have you seen the original ID?').selectOption('yes')
    await dialog.getByLabel('Reason (omit personal numbers)').fill('Original inspected')
    await dialog.getByRole('button', { name: 'Approve request' }).click()
    await dialog.getByRole('button', { name: 'Confirm: Approve request' }).click()
    await expect(dialog).toBeHidden()
    await expect(row).toContainText('approved')
    await page.goto('/manage?section=staff&search=Efua')
    await expect(page.locator('li').filter({ hasText: 'Efua Mensah' })).toContainText('admin')
  } catch {
    throw new Error(`Role-check journey stopped at ${stage}; details suppressed because the form can contain a one-time code.`)
  }
})
