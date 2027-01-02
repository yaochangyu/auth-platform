import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { newEmail, registerAndActivate, login } from '../support/member-flow'

const BASE = 'http://member.1111.com.tw:8080'

test('登入頁在後端啟用 Apple 時顯示黑底白字「使用 Apple 登入」按鈕與白色 Apple SVG 標誌', async ({ page }) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'apple'] }),
    }),
  )

  await page.goto(`${BASE}/login`)

  const appleButton = page.getByRole('button', { name: '使用 Apple 登入' })
  await expect(appleButton).toBeVisible()

  const styles = await appleButton.evaluate((el) => {
    const computed = window.getComputedStyle(el)
    const svg = el.querySelector('svg')
    const path = svg?.querySelector('path')
    const pathFill = path ? window.getComputedStyle(path).fill : null
    return {
      backgroundColor: computed.backgroundColor,
      color: computed.color,
      hasSvg: Boolean(svg),
      pathFill,
    }
  })

  expect(styles.backgroundColor).toBe('rgb(0, 0, 0)')
  expect(styles.color).toBe('rgb(255, 255, 255)')
  expect(styles.hasSvg).toBe(true)
  expect(styles.pathFill).toBe('rgb(255, 255, 255)')

  // 既有的 Google／Microsoft 按鈕維持白底深色字
  const googleButton = page.getByRole('button', { name: '使用 Google 登入' })
  await expect(googleButton).toBeVisible()
  const googleBg = await googleButton.evaluate((el) => window.getComputedStyle(el).backgroundColor)
  expect(googleBg).toBe('rgb(255, 255, 255)')
})

test('登入頁在後端未啟用 Apple 時不顯示「使用 Apple 登入」按鈕', async ({ page }) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft'] }),
    }),
  )

  await page.goto(`${BASE}/login`)

  await expect(page.getByRole('button', { name: '使用 Google 登入' })).toBeVisible()
  await expect(page.getByRole('button', { name: '使用 Apple 登入' })).toHaveCount(0)
})

test('社群登入回呼 link-required 帶 provider=apple 時提示綁定 Apple 帳號', async ({ page }) => {
  await page.goto(`${BASE}/login?social=link-required&provider=apple`)

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('綁定 Apple 帳號')
})

test('會員中心已綁定外部身分清單與未綁定按鈕正確顯示 Apple 名稱', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'apple'] }),
    }),
  )

  let linked = false
  await page.route('**/api/v1/member/social-identities', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items: linked
          ? [{ provider: 'apple', linkedAt: '2027-01-01T00:00:00Z', lastLoginAt: null }]
          : [],
        hasPassword: true,
      }),
    }),
  )

  await page.goto(`${BASE}/social-identities`)
  await expect(page.getByRole('button', { name: '綁定 Apple' })).toBeVisible()

  linked = true
  await page.reload()
  await expect(page.locator('li').getByText('Apple', { exact: true })).toBeVisible()
})

test('會員中心登入紀錄將 method=apple 顯示為「登入方式：Apple」', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await page.route('**/api/v1/member/login-attempts*', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items: [
          {
            occurredAt: '2027-01-01T00:00:00Z',
            succeeded: true,
            failureReason: null,
            method: 'apple',
            ipAddress: '203.0.113.10',
            countryCode: 'TW',
            city: 'Taipei',
            deviceType: 'desktop',
            operatingSystem: 'macOS',
            browser: 'Safari',
          },
        ],
      }),
    }),
  )

  await page.goto(`${BASE}/login-history`)
  await expect(page.getByText('登入方式：Apple', { exact: true })).toBeVisible()
})
