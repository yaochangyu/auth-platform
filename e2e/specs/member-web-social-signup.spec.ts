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

test('社群補填 Email 發生網路斷線時顯示錯誤提示並恢復可送出狀態', async ({ page }) => {
  let attempts = 0
  await page.route('**/api/v1/auth/external/complete', async (route) => {
    attempts += 1
    if (attempts === 1) {
      await route.abort()
      return
    }
    await route.fulfill({ status: 202, body: '' })
  })

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await page.locator('#social-email').fill('offline@example.com')
  const submit = page.getByRole('button', { name: '寄送驗證碼' })
  await submit.click()

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('無法連線，請檢查網路後再試一次')
  await expect(page.getByRole('link', { name: '重新登入' })).toBeHidden()
  await expect(submit).toBeEnabled()
  await expect(page.locator('#social-code')).toBeHidden()

  await submit.click()
  await expect(page.locator('#social-code')).toBeVisible()
  await expect(alert).toBeHidden()
})

test('社群補填 Email 票證無效或過期時顯示重新登入入口並可回到登入頁', async ({ page }) => {
  await page.route('**/api/v1/auth/external/complete', (route) =>
    route.fulfill({
      status: 400,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/invalid-signup-ticket',
        title: '票證或驗證碼無效、已過期或已使用',
        status: 400,
      }),
    }),
  )

  const returnUrl = `${BASE}/profile`
  await page.goto(
    `${BASE}/login?social=email-required&ticket=expired-ticket&returnUrl=${encodeURIComponent(returnUrl)}`,
  )

  await page.locator('#social-email').fill('expired@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('票證或驗證碼無效、已過期或已使用')

  const reloginLink = page.getByRole('link', { name: '重新登入' })
  await expect(reloginLink).toBeVisible()
  await reloginLink.click()

  await expect(page).not.toHaveURL(/social=/)
  await expect(page).not.toHaveURL(/ticket=/)
  expect(new URL(page.url()).searchParams.get('returnUrl')).toBe(returnUrl)
  await expect(page.getByRole('button', { name: '登入', exact: true })).toBeVisible()
})

test('社群補填 Email 驗證碼步驟票證過期或無效時保留欄位並顯示重新登入入口', async ({ page }) => {
  await page.route('**/api/v1/auth/external/complete', (route) =>
    route.fulfill({ status: 202, body: '' }),
  )
  await page.route('**/api/v1/auth/external/complete/verify', (route) =>
    route.fulfill({
      status: 400,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/invalid-signup-ticket',
        title: '票證或驗證碼無效、已過期或已使用',
        status: 400,
      }),
    }),
  )

  const returnUrl = `${BASE}/profile`
  await page.goto(
    `${BASE}/login?social=email-required&ticket=expired-ticket&returnUrl=${encodeURIComponent(returnUrl)}`,
  )

  await page.locator('#social-email').fill('verify-expired@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()
  await expect(page.locator('#social-code')).toBeVisible()

  await page.locator('#social-code').fill('123456')
  await page.getByRole('button', { name: '驗證並完成註冊' }).click()

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('票證或驗證碼無效、已過期或已使用')
  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.locator('#social-code')).toBeEditable()

  const reloginLink = page.getByRole('link', { name: '重新登入' })
  await expect(reloginLink).toBeVisible()
  await reloginLink.click()

  await expect(page).not.toHaveURL(/social=/)
  await expect(page).not.toHaveURL(/ticket=/)
  expect(new URL(page.url()).searchParams.get('returnUrl')).toBe(returnUrl)
  await expect(page.getByRole('button', { name: '登入', exact: true })).toBeVisible()
})

test('社群補填 Email 驗證碼步驟發生網路斷線時保留輸入並可再次送出', async ({ page }) => {
  await page.route('**/api/v1/auth/external/complete', (route) =>
    route.fulfill({ status: 202, body: '' }),
  )
  let verifyAttempts = 0
  await page.route('**/api/v1/auth/external/complete/verify', async (route) => {
    verifyAttempts += 1
    if (verifyAttempts === 1) {
      await route.abort()
      return
    }
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ returnUrl: `${BASE}/profile` }),
    })
  })

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await page.locator('#social-email').fill('verify-offline@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()
  await expect(page.locator('#social-code')).toBeVisible()

  await page.locator('#social-code').fill('123456')
  const verifySubmit = page.getByRole('button', { name: '驗證並完成註冊' })
  await verifySubmit.click()

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('無法連線，請檢查網路後再試一次')
  await expect(page.getByRole('link', { name: '重新登入' })).toBeHidden()
  await expect(page.locator('#social-code')).toBeVisible()
  await expect(page.locator('#social-code')).toHaveValue('123456')
  await expect(verifySubmit).toBeEnabled()

  await verifySubmit.click()
  await expect(page).toHaveURL(`${BASE}/profile`)
})

test('社群補填 Email 錯誤使用 ProblemNotice 顯示退避倒數並停用送出鈕', async ({ page }) => {
  await page.route('**/api/v1/auth/external/complete', (route) =>
    route.fulfill({
      status: 429,
      headers: { 'Retry-After': '3' },
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/email-otp-rate-limited',
        title: 'Email 驗證碼每分鐘最多寄送 1 封，請稍後再試',
        status: 429,
      }),
    }),
  )

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await page.locator('#social-email').fill('rate-limit@example.com')
  const submit = page.getByRole('button', { name: '寄送驗證碼' })
  await submit.click()

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('Email 驗證碼每分鐘最多寄送 1 封，請稍後再試')
  await expect(alert.getByText(/請於 .*後再試/)).toBeVisible()
  await expect(page.getByRole('link', { name: '重新登入' })).toBeHidden()
  await expect(submit).toBeDisabled()

  await expect(submit).toBeEnabled({ timeout: 10_000 })
  await expect(alert.getByText(/請於 .*後再試/)).toBeHidden()
})

test('社群登入 2FA 回呼依 methods 與 defaultMethod 僅顯示可用第二因子選項', async ({ page }) => {
  let emailOtpSendCount = 0
  await page.route('**/api/v1/auth/login/two-factor/email-otp', (route) => {
    emailOtpSendCount += 1
    return route.fulfill({ status: 204, body: '' })
  })

  // 1. 僅啟用 TOTP：不應出現「改用 Email 驗證碼」
  await page.goto(
    `${BASE}/login?social=two-factor&challengeToken=tok-totp&methods=totp,recovery-code&defaultMethod=totp`,
  )
  await expect(page.getByText('Authenticator 的 6 碼驗證碼')).toBeVisible()
  await expect(page.getByRole('button', { name: '改用復原碼' })).toBeVisible()
  await expect(page.getByRole('button', { name: /Email 驗證碼/ })).toBeHidden()
  expect(emailOtpSendCount).toBe(0)

  // 2. 僅啟用 Email OTP：預設切換為 Email OTP、自動寄碼，且不應出現「改用 Authenticator」
  await page.goto(
    `${BASE}/login?social=two-factor&challengeToken=tok-email&methods=email-otp,recovery-code&defaultMethod=email-otp`,
  )
  await expect(page.getByText('信箱收到的 6 碼驗證碼')).toBeVisible()
  await expect.poll(() => emailOtpSendCount).toBe(1)
  await expect(page.getByRole('button', { name: '改用復原碼' })).toBeVisible()
  await expect(page.getByRole('button', { name: '改用 Authenticator' })).toBeHidden()

  // 3. 同時啟用 TOTP 與 Email OTP：預設 TOTP，且提供切換 Email 驗證碼與復原碼
  await page.goto(
    `${BASE}/login?social=two-factor&challengeToken=tok-both&methods=totp,email-otp,recovery-code&defaultMethod=totp`,
  )
  await expect(page.getByText('Authenticator 的 6 碼驗證碼')).toBeVisible()
  await expect(page.getByRole('button', { name: '改用 Email 驗證碼' })).toBeVisible()
  await expect(page.getByRole('button', { name: '改用復原碼' })).toBeVisible()
})
