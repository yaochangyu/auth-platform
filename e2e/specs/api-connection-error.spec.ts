import type { Page, Route } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

const CONNECTION_ERROR_TEXT = '無法連線，請檢查網路後再試一次'
const MEMBER_BASE = 'http://member.1111.com.tw:8080'
const ADMIN_BASE = 'http://admin.1111.com.tw:8093'

/** 攔截符合條件的 API 請求，持續失敗直到 restored = true，回傳計數器與恢復開關 */
async function interceptApi(
  page: Page,
  pattern: string,
  options: { method?: string; fulfill?: (route: Route) => Promise<void> } = {},
) {
  const state = { requests: 0, restored: false }
  await page.route(pattern, async (route) => {
    if (options.method && route.request().method() !== options.method) {
      return route.continue()
    }
    state.requests += 1
    if (state.restored) {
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

  const state = await interceptApi(page, '**/api/v1/auth/login', { method: 'POST' })

  await member.fillLoginForm(email, 'Passw0rd!E2e#1')
  await page.getByRole('button', { name: '登入', exact: true }).click()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '登入', exact: true })).toBeEnabled()
  await expect(page.locator('#email')).toHaveValue(email)
  await expect(page.locator('#password')).toHaveValue('Passw0rd!E2e#1')

  // 不自動重送：等待後請求仍只有 1 次
  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)

  state.restored = true
  await page.getByRole('button', { name: '登入', exact: true }).click()
  await expect(page).toHaveURL(/\/member$/)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('developer-web：建立應用程式寫入請求中斷時顯示錯誤、保留表單內容、不自動重送，恢復後可送出成功', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/applications', { method: 'POST' })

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

  const state = await interceptApi(page, `**/api/v1/admin/applications/${appId}/status`, { method: 'PUT' })

  const rejectReason = '資料不完整，請補充說明'
  await admin.rejectApp(rejectReason)

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '退件申請' })).toBeEnabled()
  await expect(page.locator('#reason')).toHaveValue(rejectReason)

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)

  state.restored = true
  await page.getByRole('button', { name: '退件申請' }).click()
  await expect(page.getByText('已退件', { exact: true })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('member-web：讀取登入中的裝置清單中斷時顯示連線錯誤，恢復後重新讀取成功', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptApi(page, '**/api/v1/member/sessions', { method: 'GET' })

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()
  await expect(page).toHaveURL(/\/devices$/)
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()

  const ok = page.waitForResponse(
    (r) => r.request().method() === 'GET' && new URL(r.url()).pathname === '/api/v1/member/sessions' && r.ok(),
  )
  state.restored = true
  await page.reload()
  await ok
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText('（目前這台）')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  expect(state.requests).toBe(2)
})

test('developer-web：讀取應用程式清單中斷時顯示連線錯誤，恢復後重新讀取成功；API Key 頁讀取應用失敗也顯示錯誤', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/applications', { method: 'GET' })

  await page.getByRole('link', { name: '← 返回應用程式列表' }).click()
  await expect(page).toHaveURL(/\/apps$/)
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByText('目前沒有應用程式')).toHaveCount(0)

  const ok = page.waitForResponse(
    (r) => r.request().method() === 'GET' && new URL(r.url()).pathname === '/api/v1/applications' && r.ok(),
  )
  state.restored = true
  await page.reload()
  await ok
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.getByText('目前沒有應用程式')).toBeVisible()
  expect(state.requests).toBe(2)

  // API Key 頁只中斷 GET /applications/{id}
  await dev.gotoNewApp()
  await dev.fillAppForm({
    name: `API Key 中斷測試-${Date.now()}`,
    description: '測試 API Key 頁讀取應用失敗',
    contactEmail: 'dev-apikey@1111.com.tw',
  })
  await dev.submitAppForm()
  await expect(page).toHaveURL(/\/apps\/[0-9a-f-]{36}$/)
  const appId = page.url().split('/').pop()!

  await interceptApi(page, `**/api/v1/applications/${appId}`, { method: 'GET' })
  await dev.gotoApiKeys(appId)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
})

test('admin-web：讀取全平台應用程式清單中斷時顯示連線錯誤，恢復後重新讀取成功', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const admin = new AdminPage(page)
  await admin.gotoMembers()
  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()

  const state = await interceptApi(page, '**/api/v1/admin/applications*', { method: 'GET' })

  await admin.gotoApplications()
  await expect(page).toHaveURL(/\/applications$/)
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByText('沒有符合條件的應用程式。')).toHaveCount(0)

  const ok = page.waitForResponse(
    (r) => r.request().method() === 'GET' && new URL(r.url()).pathname === '/api/v1/admin/applications' && r.ok(),
  )
  state.restored = true
  await page.reload()
  await ok
  await expect(page.getByText('載入中...')).toHaveCount(0)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('member-web：已登入者重新整理時讀取登入狀態中斷，不可導到登入頁，顯示連線錯誤並可重試成功', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET' })

  await page.reload()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page).toHaveURL(/\/member$/)
  await expect(page.getByRole('heading', { name: '會員中心' })).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '修改密碼' })).toHaveCount(0)
  await expect(page.locator('#email')).toHaveCount(0)
  await expect(page.getByRole('button', { name: '重新載入', exact: true })).toHaveCount(0)
  const retryButton = page.getByRole('button', { name: '重試', exact: true })
  await expect(retryButton).toBeVisible()

  await page.evaluate(() => {
    ;(window as unknown as Record<string, unknown>).__noReloadMarker = 'alive'
  })

  // 仍中斷時按一次重試：不重載整頁、錯誤仍在、網址仍在 /member
  await retryButton.click()
  await expect.poll(() => state.requests).toBe(2)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page).toHaveURL(/\/member$/)

  state.restored = true
  await retryButton.click()
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  expect(await page.evaluate(() => (window as unknown as Record<string, unknown>).__noReloadMarker)).toBe('alive')
  expect(state.requests).toBe(3)
})

test('防護案例：伺服器回傳 4xx 與 5xx 與非 JSON 回應時沿用原本行為，不顯示連線失敗訊息', async ({ page, mailpit }) => {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)

  // 1. 4xx（密碼錯誤 → 401）沿用後端錯誤訊息
  await member.gotoLogin()
  await member.fillLoginForm(email, 'WrongPassw0rd!999')
  await member.submitLogin()

  const alert = page.getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(alert).not.toBeEmpty()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)

  // 2. 5xx（模擬伺服器 500 ProblemDetails）沿用原本錯誤內容
  const state500 = await interceptApi(page, '**/api/v1/auth/login', {
    method: 'POST',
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

  // 3. 502 + text/html（非 JSON 回應）：不顯示連線錯誤，登入按鈕恢復可用
  state500.restored = true
  await interceptApi(page, '**/api/v1/auth/login', {
    method: 'POST',
    fulfill: (route) =>
      route.fulfill({
        status: 502,
        contentType: 'text/html',
        body: '<html><body>Bad Gateway</body></html>',
      }),
  })
  await member.submitLogin()
  await expect(page.getByRole('button', { name: '登入', exact: true })).toBeEnabled()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)

  // 4. GET /api/v1/member/profile 回 500 後前往 /member：照舊導到 /login?returnUrl=/member，沒有連線錯誤與重試
  await interceptApi(page, '**/api/v1/member/profile', {
    method: 'GET',
    fulfill: (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: '伺服器內部錯誤', status: 500 }),
      }),
  })
  await page.goto(`${MEMBER_BASE}/member`)
  await expect(page).toHaveURL(/\/login\?returnUrl=(%2F|\/)member$/)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  await expect(page.getByRole('button', { name: '重試', exact: true })).toHaveCount(0)
})

test('C1：member-web 填寫密碼欄後切頁時 profile 中斷，保留已填內容與導覽列，重試後進入目標頁', async ({ page, mailpit }) => {
  const email = await signInMemberToProfile(page, mailpit)
  await page.locator('#currentPassword').fill('DraftPass!123')

  const state = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET' })
  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retryButton = page.getByRole('button', { name: '重試', exact: true })
  await expect(retryButton).toBeVisible()
  await expect(page).not.toHaveURL(/\/login/)
  await expect(page.locator('#currentPassword')).toHaveValue('DraftPass!123')
  await expect(page.locator('header').getByText(email)).toBeVisible()
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toHaveCount(0)

  state.restored = true
  await retryButton.click()
  await expect(page).toHaveURL(/\/devices$/)
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
})

test('C2：member-web 前往 /member 時 password/status 中斷，不顯示會員內容，重試後可進入', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptApi(page, '**/api/v1/member/password/status', { method: 'GET' })

  await page.reload()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retryButton = page.getByRole('button', { name: '重試', exact: true })
  await expect(retryButton).toBeVisible()
  await expect(page.getByRole('heading', { name: '會員中心' })).toHaveCount(0)

  state.restored = true
  await retryButton.click()
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
})

test('C3：member-web /password-expired 的 profile 或 password/status 中斷時留在原頁、不顯示表單，重試後顯示表單', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)

  // 第一輪：profile 中斷
  const profileState = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET' })
  await page.goto(`${MEMBER_BASE}/password-expired`)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retry1 = page.getByRole('button', { name: '重試', exact: true })
  await expect(retry1).toBeVisible()
  await expect(page).toHaveURL(/\/password-expired$/)
  await expect(page.locator('#newPassword')).toHaveCount(0)

  profileState.restored = true
  await retry1.click()
  await expect(page.locator('#newPassword')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)

  // 第二輪：password/status 中斷
  const statusState = await interceptApi(page, '**/api/v1/member/password/status', { method: 'GET' })
  await page.reload()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retry2 = page.getByRole('button', { name: '重試', exact: true })
  await expect(retry2).toBeVisible()
  await expect(page).toHaveURL(/\/password-expired$/)
  await expect(page.locator('#newPassword')).toHaveCount(0)

  statusState.restored = true
  await retry2.click()
  await expect(page.locator('#newPassword')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
})

test('C4：member-web /account/edit 儲存顯示名稱後 GET profile 中斷，保留已填與導覽列，重試不重送 PATCH', async ({ page, mailpit }) => {
  const email = await signInMemberToProfile(page, mailpit)
  const member = new MemberPage(page)
  await member.gotoAccountEdit()
  await expect(page.getByRole('heading', { name: '編輯會員資料' })).toBeVisible()

  await page.locator('#newEmail').fill('draft-new@1111.com.tw')
  await page.locator('#displayName').fill('新顯示名稱')

  let patchCount = 0
  await page.route('**/api/v1/member/profile', async (route) => {
    if (route.request().method() === 'PATCH') {
      patchCount += 1
      return route.continue()
    }
    return route.continue()
  })

  const profileGetState = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET' })
  await page.getByRole('button', { name: '儲存' }).click()

  await expect(page.getByText('顯示名稱已更新。')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retryButton = page.getByRole('button', { name: '重試', exact: true })
  await expect(retryButton).toBeVisible()
  await expect(page.locator('header').getByText(email)).toBeVisible()
  await expect(page.locator('#newEmail')).toHaveValue('draft-new@1111.com.tw')

  profileGetState.restored = true
  await retryButton.click()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  expect(patchCount).toBe(1)
})

test('C5：member-web /oauth/consent 讀取 profile 中斷保留 consent_id 並可重試；同意內容中斷顯示錯誤且無同意按鈕', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const consentUrl = `${MEMBER_BASE}/oauth/consent?consent_id=test-consent-123`

  // 第一段：profile 中斷
  const profileState = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET' })
  await page.goto(consentUrl)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '重試', exact: true })).toBeVisible()
  expect(page.url()).toBe(consentUrl)

  // 第二段：恢復 profile，中斷同意內容讀取
  profileState.restored = true
  await interceptApi(page, '**/api/v1/oauth/consent/**', { method: 'GET' })
  await page.getByRole('button', { name: '重試', exact: true }).click()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '同意' })).toHaveCount(0)
})

test('C6：member-web /two-factor 狀態讀取中斷時顯示連線錯誤', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  await interceptApi(page, '**/api/v1/member/two-factor', { method: 'GET' })
  await new MemberPage(page).gotoTwoFactor()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
})

test('C7：member-web /social-identities 與 /connected-apps 清單中斷時顯示連線錯誤且不顯示沒有資料', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)

  await interceptApi(page, '**/api/v1/member/social-identities', { method: 'GET' })
  await page.goto(`${MEMBER_BASE}/social-identities`)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByText('目前沒有綁定任何社群帳號。')).toHaveCount(0)

  await interceptApi(page, '**/api/v1/member/connected-apps', { method: 'GET' })
  await page.goto(`${MEMBER_BASE}/connected-apps`)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByText('目前尚未授權任何第三方應用程式。')).toHaveCount(0)
})

test('C8：member-web /confirm-email-change?token=x 中斷時顯示連線錯誤，不顯示缺少權杖', async ({ page }) => {
  await interceptApi(page, '**/api/v1/auth/confirm-email-change', { method: 'POST' })
  await page.goto(`${MEMBER_BASE}/confirm-email-change?token=x`)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByText('連結中缺少驗證權杖。')).toHaveCount(0)
})

test('C9：admin-web GET /api/v1/setup 中斷時留在原頁並可重試，回 500 時照舊走登入流程', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const admin = new AdminPage(page)

  // 1. 前往 /applications 時 /setup 中斷
  const state1 = await interceptApi(page, '**/api/v1/setup', { method: 'GET' })
  await admin.gotoApplications()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retry1 = page.getByRole('button', { name: '重試', exact: true })
  await expect(retry1).toBeVisible()
  await expect(page).toHaveURL(/\/applications$/)
  await expect(page.getByRole('heading', { name: '初始設定' })).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toHaveCount(0)

  state1.restored = true
  await retry1.click()
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)

  // 2. 前往 /setup 時 /setup 中斷
  const state2 = await interceptApi(page, '**/api/v1/setup', { method: 'GET' })
  await page.goto(`${ADMIN_BASE}/setup`)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retry2 = page.getByRole('button', { name: '重試', exact: true })
  await expect(retry2).toBeVisible()
  await expect(page).toHaveURL(/\/setup$/)
  await expect(page.getByRole('heading', { name: '初始設定' })).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toHaveCount(0)

  state2.restored = true
  await retry2.click()
  await expect(page).toHaveURL(/\/applications$/)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()

  // 3. 清除 Cookie 後回 500：照舊走登入流程（導往授權端）
  await page.context().clearCookies()
  await interceptApi(page, '**/api/v1/setup', {
    method: 'GET',
    fulfill: (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ title: '伺服器錯誤', status: 500 }) }),
  })
  await page.goto(`${ADMIN_BASE}/applications`)
  await expect(page).toHaveURL(/\/connect\/authorize|\/login/)
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
})

test('C10：admin-web 初始設定頁送出中斷時保留五個欄位與按鈕可用，恢復後改顯示伺服器錯誤', async ({ page }) => {
  await interceptApi(page, '**/api/v1/setup', {
    method: 'GET',
    fulfill: (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ required: true }) }),
  })
  const postState = await interceptApi(page, '**/api/v1/setup/admin', { method: 'POST' })

  await page.goto(`${ADMIN_BASE}/setup`)
  await expect(page.getByRole('heading', { name: '初始設定' })).toBeVisible()

  await page.locator('#token').fill('setup-token-123')
  await page.locator('#email').fill('first-admin@1111.com.tw')
  await page.locator('#password').fill('AdminPass!123')
  await page.locator('#confirmPassword').fill('AdminPass!123')
  await page.locator('#displayName').fill('系統管理員')

  await page.getByRole('button', { name: '建立管理員' }).click()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  await expect(page.getByRole('button', { name: '建立管理員' })).toBeEnabled()
  await expect(page.locator('#token')).toHaveValue('setup-token-123')
  await expect(page.locator('#email')).toHaveValue('first-admin@1111.com.tw')
  await expect(page.locator('#password')).toHaveValue('AdminPass!123')
  await expect(page.locator('#confirmPassword')).toHaveValue('AdminPass!123')
  await expect(page.locator('#displayName')).toHaveValue('系統管理員')
  expect(postState.requests).toBe(1)

  postState.restored = true
  await interceptApi(page, '**/api/v1/setup/admin', {
    method: 'POST',
    fulfill: (route) =>
      route.fulfill({
        status: 400,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: '啟動權杖無效', status: 400 }),
      }),
  })
  await page.getByRole('button', { name: '建立管理員' }).click()
  await expect(page.getByText('啟動權杖無效')).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
})

test('C11：member-web 與 #177 併發：profile 中斷且程式檔失敗時先顯示連線錯誤，恢復 profile 按重試後進入 #177 恢復流程', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)

  const profileState = await interceptApi(page, '**/api/v1/member/profile', { method: 'GET' })
  let chunkRequests = 0
  await page.route('**/assets/DevicesView-*.js', async (route) => {
    chunkRequests += 1
    await route.abort('failed')
  })

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()

  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toBeVisible()
  const retryButton = page.getByRole('button', { name: '重試', exact: true })
  await expect(retryButton).toBeVisible()
  await expect(page.getByRole('button', { name: '重新載入', exact: true })).toHaveCount(0)
  expect(chunkRequests).toBe(0)

  profileState.restored = true
  await retryButton.click()

  await expect(page.getByText('頁面載入失敗')).toBeVisible()
  await expect(page.getByRole('button', { name: '重新載入', exact: true })).toBeVisible()
  await expect(page.getByText(CONNECTION_ERROR_TEXT)).toHaveCount(0)
  expect(chunkRequests).toBe(2)

  await page.waitForTimeout(2000)
  expect(chunkRequests).toBe(2)
})
