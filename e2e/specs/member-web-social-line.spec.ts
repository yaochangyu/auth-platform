import { test, expect } from '../support/test-fixtures'

const BASE = 'http://member.1111.com.tw:8080'

async function mockAuthenticatedMember(page: import('@playwright/test').Page) {
  await page.route('**/api/v1/member/profile', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        id: 'member-1',
        email: 'line-user@example.com',
        displayName: 'LINE 測試員',
        status: 'Active',
        authSource: 'database',
        emailVerifiedAt: null,
        createdAt: '2027-01-01T00:00:00Z',
      }),
    }),
  )
  await page.route('**/api/v1/member/password/status', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        hasPassword: true,
        expiringSoon: false,
        expired: false,
        changeRequired: false,
      }),
    }),
  )
}

test('登入頁顯示符合 LINE 品牌規範的「使用 LINE 登入」按鈕，且 Google 與 Microsoft 維持白底', async ({ page }) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'line'] }),
    }),
  )

  await page.goto(`${BASE}/login`)

  const googleBtn = page.getByRole('button', { name: '使用 Google 登入' })
  const microsoftBtn = page.getByRole('button', { name: '使用 Microsoft 登入' })
  const lineBtn = page.getByRole('button', { name: '使用 LINE 登入' })

  await expect(googleBtn).toBeVisible()
  await expect(microsoftBtn).toBeVisible()
  await expect(lineBtn).toBeVisible()

  await expect(googleBtn).toHaveCSS('background-color', 'rgb(255, 255, 255)')
  await expect(microsoftBtn).toHaveCSS('background-color', 'rgb(255, 255, 255)')

  // LINE 官方規範：底色 #06C755、文字 #FFFFFF、白色官方 SVG 圖示
  await expect(lineBtn).toHaveCSS('background-color', 'rgb(6, 199, 85)')
  await expect(lineBtn).toHaveCSS('color', 'rgb(255, 255, 255)')
  const lineSvg = lineBtn.locator('svg')
  await expect(lineSvg).toBeVisible()
  // 確保不是落入其他提供者的彩色 SVG，主要圖示路徑為白色單色
  await expect(lineSvg.locator('path').first()).toHaveCSS('fill', 'rgb(255, 255, 255)')
})

test('社群登入 link-required 回呼顯示 LINE 提示文案', async ({ page }) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'line'] }),
    }),
  )

  await page.goto(`${BASE}/login?social=link-required&provider=line`)

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toHaveText(
    '這個 Email 已有會員帳號。請先以原本的方式登入，再到會員中心綁定 LINE 帳號。',
  )
})

test('已綁定社群帳號管理清單顯示 LINE 名稱與未綁定時的綁定按鈕', async ({ page }) => {
  await mockAuthenticatedMember(page)
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'line'] }),
    }),
  )

  let linked = true
  await page.route('**/api/v1/member/social-identities', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items: linked
          ? [
              {
                provider: 'line',
                linkedAt: '2027-01-01T00:00:00Z',
                lastLoginAt: '2027-01-02T00:00:00Z',
              },
            ]
          : [],
        hasPassword: true,
      }),
    }),
  )

  await page.goto(`${BASE}/social-identities`)
  await expect(page.getByText('LINE', { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '綁定 LINE' })).toHaveCount(0)

  linked = false
  await page.reload()
  await expect(page.getByRole('button', { name: '綁定 LINE' })).toBeVisible()
})

test('登入紀錄頁將 line 顯示為「登入方式：LINE」', async ({ page }) => {
  await mockAuthenticatedMember(page)
  await page.route('**/api/v1/member/login-attempts', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items: [
          {
            occurredAt: '2027-01-02T00:00:00Z',
            succeeded: true,
            failureReason: null,
            method: 'line',
            ipAddress: '127.0.0.1',
            countryCode: 'TW',
            city: 'Taipei',
            deviceType: 'desktop',
            operatingSystem: 'Linux',
            browser: 'Chrome',
          },
        ],
      }),
    }),
  )

  await page.goto(`${BASE}/login-history`)
  await expect(page.getByRole('heading', { name: '登入紀錄' })).toBeVisible()
  await expect(page.getByText('登入方式：LINE', { exact: true })).toBeVisible()
})
