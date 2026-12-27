import type { Page, Route } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

const CONNECTION_ERROR_TEXT = '無法連線，請檢查網路後再試一次'

/** 攔截符合條件的 API 請求，回傳計數器與恢復開關 */
async function interceptApi(
  page: Page,
  pattern: string,
  options: { method?: string; shouldFail?: (n: number) => boolean; fulfill?: (route: Route) => Promise<void> } = {},
) {
  const state = { requests: 0, restored: false }
  const shouldFail = options.shouldFail ?? ((n: number) => n === 1)
  await page.route(pattern, async (route) => {
    if (options.method && route.request().method() !== options.method) {
      return route.continue()
    }
    state.requests += 1
    if (state.restored || !shouldFail(state.requests)) {
      return route.continue()
    }
    if (options.fulfill) {
      return options.fulfill(route)
    }
    return route.abort('failed')
  })
  return state
}

async function signInAsAdmin(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)
}

async function signInDeveloperToApps(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const dev = new DeveloperPage(page)
  await dev.gotoApps()
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
}

async function signInMemberToProfile(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  return email
}

test('member-web：登入請求連線中斷時顯示錯誤、保留已填內容、不自動重送，恢復後可成功登入', async ({ page, mailpit }) => {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)

  await member.gotoLogin()
  await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/auth/login', { method: 'POST', shouldFail: (n) => n === 1 })

  await member.fillLoginForm(email, 'Passw0rd!E2e#1')
  await member.submitLogin()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '登入' })).toBeEnabled()
  await expect(page.locator('#email')).toHaveValue(email)
  await expect(page.locator('#password')).toHaveValue('Passw0rd!E2e#1')

  // 不自動重送：等待後請求仍只有 1 次
  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)

  state.restored = true
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('developer-web：建立應用程式寫入請求中斷時顯示錯誤、保留表單內容、不自動重送，恢復後可送出成功', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/applications', { method: 'POST', shouldFail: (n) => n === 1 })

  const appData = {
    name: '連線錯誤測試應用',
    description: '測試送出中斷保留表單',
    contactEmail: 'dev-abort@1111.com.tw',
  }
  await dev.fillAppForm(appData)
  await dev.submitAppForm()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '送出審核申請' })).toBeEnabled()
  await expect(page.locator('#name')).toHaveValue(appData.name)
  await expect(page.locator('#description')).toHaveValue(appData.description)
  await expect(page.locator('#contactEmail')).toHaveValue(appData.contactEmail)
  await expect(page.locator('#purpose')).toHaveValue('E2E 測試用途')
  await expect(page.locator('#sub-redirectUris')).toHaveValue('https://example.com/callback')

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)

  state.restored = true
  await dev.submitAppForm()
  await expect(page).toHaveURL(/\/apps\/[0-9a-f-]{36}$/)
  await expect(page.getByRole('heading', { name: appData.name })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('admin-web：審核應用程式寫入請求中斷時顯示錯誤、保留退件原因、不自動重送，恢復後可送出成功', async ({ page, mailpit }) => {
  // 先由開發者建立待審核應用程式
  await signInDeveloperToApps(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  const appName = `Admin 寫入中斷測試-${Date.now()}`
  await dev.fillAppForm({
    name: appName,
    description: '測試管理員寫入中斷',
    contactEmail: 'admin-abort@1111.com.tw',
  })
  await dev.submitAppForm()
  await expect(page).toHaveURL(/\/apps\/[0-9a-f-]{36}$/)
  const appId = page.url().split('/').pop()!

  // 清除開發者登入狀態，改以管理員身分登入並進入該應用程式詳情頁
  await page.context().clearCookies()
  await signInAsAdmin(page, mailpit)
  const admin = new AdminPage(page)
  await admin.gotoAppDetail(appId)
  await expect(page.getByRole('heading', { name: appName })).toBeVisible()

  const state = await interceptApi(page, `**/api/v1/admin/applications/${appId}/status`, {
    method: 'PUT',
    shouldFail: (n) => n === 1,
  })

  const rejectReason = '資料不完整，請補充說明'
  await admin.rejectApp(rejectReason)

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '退件申請' })).toBeEnabled()
  await expect(page.locator('#reason')).toHaveValue(rejectReason)

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)

  state.restored = true
  await page.getByRole('button', { name: '退件申請' }).click()
  await expect(page.getByText('已退件')).toBeVisible()
  expect(state.requests).toBe(2)
})

test('member-web：讀取登入中的裝置清單中斷時顯示連線錯誤，恢復後重新讀取成功', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptApi(page, '**/api/v1/member/sessions', { method: 'GET', shouldFail: (n) => n === 1 })

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()
  await expect(page).toHaveURL(/\/devices$/)
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()

  state.restored = true
  await page.reload()
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  await expect(page.getByText('（目前這台）')).toBeVisible()
  expect(state.requests).toBe(2)
})

test('developer-web：讀取應用程式清單中斷時顯示連線錯誤，恢復後重新讀取成功', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/applications', { method: 'GET', shouldFail: (n) => n === 1 })

  await page.getByRole('link', { name: '← 返回應用程式列表' }).click()
  await expect(page).toHaveURL(/\/apps$/)
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()

  state.restored = true
  await page.reload()
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('admin-web：讀取全平台應用程式清單中斷時顯示連線錯誤，恢復後重新讀取成功', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const admin = new AdminPage(page)
  await admin.gotoMembers()
  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/admin/applications*', { method: 'GET', shouldFail: (n) => n === 1 })

  await admin.gotoApplications()
  await expect(page).toHaveURL(/\/applications$/)
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()

  state.restored = true
  await page.reload()
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('member-web：已登入者重新整理時讀取登入狀態中斷，不可導到登入頁，顯示連線錯誤並可重試成功', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET', shouldFail: (n) => n === 1 })

  await page.reload()

  await expect(page).toHaveURL(/\/member$/)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retryButton = page.getByRole('button', { name: /重試|再試|重新載入/ })
  await expect(retryButton).toBeVisible()

  state.restored = true
  await retryButton.click()
  await expect(page).toHaveURL(/\/member$/)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  expect(state.requests).toBe(2)
})

test('防護案例：伺服器回傳 4xx 與 5xx 時沿用原本錯誤內容，不顯示連線失敗訊息', async ({ page, mailpit }) => {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)

  // 1. 4xx（密碼錯誤 → 401）沿用後端錯誤訊息
  await member.gotoLogin()
  await member.fillLoginForm(email, 'WrongPassw0rd!999')
  await member.submitLogin()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)

  // 2. 5xx（模擬伺服器 500 ProblemDetails）沿用原本錯誤內容
  await interceptApi(page, '**/api/v1/auth/login', {
    method: 'POST',
    shouldFail: () => true,
    fulfill: (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: '伺服器內部錯誤', status: 500 }),
      }),
  })

  await member.submitLogin()
  await expect(page.getByText('伺服器內部錯誤')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
})
