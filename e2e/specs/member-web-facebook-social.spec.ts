import { test, expect } from '../support/test-fixtures'

const BASE = 'http://member.1111.com.tw:8080'

async function mockAuthenticatedDatabaseMember(page: import('@playwright/test').Page) {
  await page.route('**/api/v1/member/profile', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        id: 'member-1',
        email: 'member@example.com',
        displayName: '測試會員',
        status: 'Active',
        authSource: 'database',
        emailVerifiedAt: '2026-12-01T00:00:00Z',
        createdAt: '2026-12-01T00:00:00Z',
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

test('登入頁在後端啟用 facebook 時顯示符合 Meta 品牌規範的「使用 Facebook 登入」按鈕，並導向正確登入端點', async ({
  page,
}) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'facebook'] }),
    }),
  )

  const returnUrl = `${BASE}/member`
  await page.goto(`${BASE}/login?returnUrl=${encodeURIComponent(returnUrl)}`)

  const fbButton = page.getByRole('button', { name: '使用 Facebook 登入' })
  await expect(fbButton).toBeVisible()
  const fbSvgPaths = fbButton.locator('svg path')
  await expect(fbSvgPaths).toHaveCount(1)
  await expect(fbSvgPaths.first()).toHaveCSS('fill', 'rgb(255, 255, 255)')

  await expect(fbButton).toHaveCSS('background-color', 'rgb(24, 119, 242)')
  await expect(fbButton).toHaveCSS('color', 'rgb(255, 255, 255)')

  await fbButton.hover()
  await expect(fbButton).toHaveCSS('background-color', 'rgb(22, 111, 229)')

  const requestedUrls: string[] = []
  await page.route('**/api/v1/auth/external/facebook/login*', async (route) => {
    requestedUrls.push(route.request().url())
    await route.fulfill({ status: 200, contentType: 'text/plain', body: 'ok' })
  })

  await fbButton.click()
  await expect.poll(() => requestedUrls.length).toBe(1)
  expect(requestedUrls[0]).toContain(`/api/v1/auth/external/facebook/login?returnUrl=${encodeURIComponent(returnUrl)}`)
})

test('登入頁在後端未啟用 facebook 時不顯示「使用 Facebook 登入」按鈕', async ({ page }) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft'] }),
    }),
  )

  await page.goto(`${BASE}/login`)

  await expect(page.getByRole('button', { name: '使用 Google 登入' })).toBeVisible()
  await expect(page.getByRole('button', { name: '使用 Facebook 登入' })).toBeHidden()
})

test('社群登入回呼 link-required 帶入 facebook 時顯示「Facebook」名稱', async ({ page }) => {
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'facebook'] }),
    }),
  )

  await page.goto(`${BASE}/login?social=link-required&provider=facebook`)

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('綁定 Facebook 帳號')
  await expect(alert).not.toContainText('綁定 社群 帳號')
})

test('已綁定的社群帳號頁正確顯示「Facebook」已綁定項目與未綁定時的「綁定 Facebook」按鈕', async ({ page }) => {
  await mockAuthenticatedDatabaseMember(page)
  await page.route('**/api/v1/auth/external/providers', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ providers: ['google', 'microsoft', 'facebook'] }),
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
                provider: 'facebook',
                linkedAt: '2026-12-30T00:00:00Z',
                lastLoginAt: '2026-12-31T00:00:00Z',
              },
            ]
          : [],
        hasPassword: true,
      }),
    }),
  )

  await page.goto(`${BASE}/social-identities`)
  await expect(page.getByText('Facebook', { exact: true })).toBeVisible()

  linked = false
  await page.reload()
  await expect(page.getByRole('button', { name: '綁定 Facebook' })).toBeVisible()
})

test('登入紀錄頁將 method=facebook 顯示為「Facebook」', async ({ page }) => {
  await mockAuthenticatedDatabaseMember(page)
  await page.route('**/api/v1/member/login-attempts*', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        items: [
          {
            occurredAt: '2026-12-31T00:00:00Z',
            succeeded: true,
            method: 'facebook',
            ipAddress: '127.0.0.1',
            deviceType: 'desktop',
            operatingSystem: 'Linux',
            browser: 'Chromium',
          },
        ],
      }),
    }),
  )

  await page.goto(`${BASE}/login-history`)
  await expect(page.getByText('登入方式：Facebook', { exact: true })).toBeVisible()
})
