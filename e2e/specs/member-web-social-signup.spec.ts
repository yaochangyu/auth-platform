import { test, expect } from '../support/test-fixtures'

const BASE = 'http://member.1111.com.tw:8080'

test('社群補填 Email 送出收到 202 後顯示統一收信提示與驗證碼欄位', async ({ page }) => {
  await page.route('**/api/v1/auth/external/complete', (route) =>
    route.fulfill({ status: 202, body: '' }),
  )

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await expect(page.locator('#social-email')).toBeVisible()
  await page.locator('#social-email').fill('social-enum@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()

  await expect(page.getByText('請到信箱收信，依信中說明完成下一步。')).toBeVisible()
  await expect(page.locator('#social-code')).toBeVisible()
})

test('社群補填 Email 送出後可重新寄送驗證碼，且 429 限流時保留驗證碼欄位並顯示錯誤', async ({ page }) => {
  const payloads: Array<{ ticket?: string; email?: string }> = []
  await page.route('**/api/v1/auth/external/complete', async (route) => {
    payloads.push(route.request().postDataJSON() as { ticket?: string; email?: string })
    // 第 2 次回 202 代表已過 60 秒冷卻期；第 3 次回 429 代表仍在冷卻期內。
    if (payloads.length <= 2) {
      await route.fulfill({ status: 202, body: '' })
      return
    }
    await route.fulfill({
      status: 429,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/email-otp-rate-limited',
        title: 'Email 驗證碼每分鐘最多寄送 1 封，請稍後再試',
        status: 429,
      }),
    })
  })

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await expect(page.locator('#social-email')).toBeVisible()
  await page.locator('#social-email').fill('first@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()

  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.locator('#social-email')).toBeDisabled()

  await page.locator('#social-code').fill('111111')
  await page.getByRole('button', { name: '重新寄送驗證碼' }).click()
  await expect.poll(() => payloads.length).toBe(2)
  expect(payloads[1]).toEqual({ ticket: 'fake-ticket', email: 'first@example.com' })
  await expect(page.locator('#social-code')).toHaveValue('')

  await page.locator('#social-code').fill('222222')
  await page.getByRole('button', { name: '重新寄送驗證碼' }).click()
  await expect(page.getByText('Email 驗證碼每分鐘最多寄送 1 封，請稍後再試')).toBeVisible()
  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.locator('#social-code')).toHaveValue('222222')
})

test('社群補填 Email 送出後可改填 Email 並重新寄送驗證碼', async ({ page }) => {
  const payloads: Array<{ ticket?: string; email?: string }> = []
  await page.route('**/api/v1/auth/external/complete', async (route) => {
    payloads.push(route.request().postDataJSON() as { ticket?: string; email?: string })
    // 第 2 次（改填後立即送出）回 429 代表仍在 60 秒冷卻期；第 3 次回 202 代表已過 60 秒冷卻期。
    if (payloads.length === 2) {
      await route.fulfill({
        status: 429,
        contentType: 'application/problem+json',
        body: JSON.stringify({
          type: 'https://auth.1111.com.tw/errors/email-otp-rate-limited',
          title: 'Email 驗證碼每分鐘最多寄送 1 封，請稍後再試',
          status: 429,
        }),
      })
      return
    }
    await route.fulfill({ status: 202, body: '' })
  })
  await page.route('**/api/v1/auth/external/complete/verify', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ returnUrl: `${BASE}/profile` }),
    }),
  )

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await expect(page.locator('#social-email')).toBeVisible()
  await page.locator('#social-email').fill('wrong@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()

  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.locator('#social-email')).toBeDisabled()
  await page.locator('#social-code').fill('111111')

  await page.getByRole('button', { name: '改填 Email' }).click()
  await expect(page.locator('#social-email')).toBeEnabled()
  await expect(page.locator('#social-code')).toBeHidden()

  await page.locator('#social-email').fill('correct@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()
  await expect(page.getByText('Email 驗證碼每分鐘最多寄送 1 封，請稍後再試')).toBeVisible()
  await expect(page.locator('#social-email')).toBeEnabled()
  await expect(page.locator('#social-email')).toHaveValue('correct@example.com')
  await expect(page.locator('#social-code')).toBeHidden()

  await page.getByRole('button', { name: '寄送驗證碼' }).click()
  await expect.poll(() => payloads.length).toBe(3)
  expect(payloads[2]).toEqual({ ticket: 'fake-ticket', email: 'correct@example.com' })
  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.locator('#social-code')).toHaveValue('')
  await expect(page.locator('#social-email')).toBeDisabled()

  const verifyRequest = page.waitForRequest('**/api/v1/auth/external/complete/verify')
  await page.locator('#social-code').fill('654321')
  await page.getByRole('button', { name: '驗證並完成註冊' }).click()
  expect((await verifyRequest).postDataJSON()).toEqual({
    ticket: 'fake-ticket',
    email: 'correct@example.com',
    code: '654321',
  })
})

test('社群補填 Email 改填遇 429 時可返回輸入原 Email 的驗證碼', async ({ page }) => {
  const payloads: Array<{ ticket?: string; email?: string }> = []
  await page.route('**/api/v1/auth/external/complete', async (route) => {
    payloads.push(route.request().postDataJSON() as { ticket?: string; email?: string })
    if (payloads.length === 1) {
      await route.fulfill({ status: 202, body: '' })
      return
    }
    await route.fulfill({
      status: 429,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/email-otp-rate-limited',
        title: 'Email 驗證碼每分鐘最多寄送 1 封，請稍後再試',
        status: 429,
      }),
    })
  })
  await page.route('**/api/v1/auth/external/complete/verify', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ returnUrl: `${BASE}/profile` }),
    }),
  )

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await page.locator('#social-email').fill('first@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()
  await expect(page.locator('#social-code')).toBeVisible()

  await page.getByRole('button', { name: '改填 Email' }).click()
  await page.locator('#social-email').fill('other@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()
  await expect(page.getByText('Email 驗證碼每分鐘最多寄送 1 封，請稍後再試')).toBeVisible()

  await page.getByRole('button', { name: '返回輸入驗證碼' }).click()
  await expect(page.locator('#social-email')).toBeDisabled()
  await expect(page.locator('#social-email')).toHaveValue('first@example.com')
  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.getByText('Email 驗證碼每分鐘最多寄送 1 封，請稍後再試')).toBeHidden()

  const verifyRequest = page.waitForRequest('**/api/v1/auth/external/complete/verify')
  await page.locator('#social-code').fill('123456')
  await page.getByRole('button', { name: '驗證並完成註冊' }).click()
  expect((await verifyRequest).postDataJSON()).toEqual({
    ticket: 'fake-ticket',
    email: 'first@example.com',
    code: '123456',
  })
})
