import type { Page, Route } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

const CONNECTION_ERROR_TEXT = '無法連線，請檢查網路後再試一次'
const DEVELOPER_APPS_URL = /developer\.1111\.com\.tw:8092\/apps$/
const ADMIN_APPS_URL = /admin\.1111\.com\.tw:8093\/applications$/
const MEMBER_PROFILE_URL = /member\.1111\.com\.tw:8080\/member$/
const MEMBER_LOGIN_URL = /member\.1111\.com\.tw:8080\/login/

/** 攔截登出請求，持續失敗直到 restored = true，回傳請求計數與恢復開關 */
async function interceptLogout(
  page: Page,
  options: { fulfill?: (route: Route) => Promise<void> } = {},
) {
  const state = { requests: 0, restored: false }
  await page.route('**/api/v1/auth/logout', async (route) => {
    if (route.request().method() !== 'POST') {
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

/** 植入不重載標記並追蹤 OAuth 重登與未捕獲頁面錯誤 */
async function trackNavigationAndErrors(page: Page) {
  await page.evaluate(() => {
    ;(window as unknown as { __noReloadMarker?: string }).__noReloadMarker = 'alive'
  })
  const tracker = { authorizeRequests: 0, tokenRequests: 0, pageErrors: [] as Error[] }
  page.on('request', (req) => {
    const url = req.url()
    if (url.includes('/connect/authorize')) tracker.authorizeRequests += 1
    if (url.includes('/connect/token')) tracker.tokenRequests += 1
  })
  page.on('pageerror', (err) => {
    tracker.pageErrors.push(err)
  })
  return tracker
}

async function expectNoReload(page: Page, tracker: { authorizeRequests: number; tokenRequests: number; pageErrors: Error[] }) {
  const marker = await page.evaluate(() => (window as unknown as { __noReloadMarker?: string }).__noReloadMarker)
  expect(marker).toBe('alive')
  expect(tracker.authorizeRequests).toBe(0)
  expect(tracker.tokenRequests).toBe(0)
  expect(tracker.pageErrors).toEqual([])
}

async function expectLoggedOutToLoginPage(page: Page) {
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
  await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()
}

async function signInDeveloperToApps(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const dev = new DeveloperPage(page)
  await dev.gotoApps()
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  return { email, dev }
}

async function signInAdminToApplications(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)
  const admin = new AdminPage(page)
  await admin.gotoApplications()
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  return { email, admin }
}

async function signInMemberToProfile(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  return { email, member }
}

test('developer-web：按登出時連線中斷，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, dev } = await signInDeveloperToApps(page, mailpit)
  const state = await interceptLogout(page)
  const tracker = await trackNavigationAndErrors(page)

  await dev.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  // 不自動重送登出、不觸發重載或 OAuth 無感重登
  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await dev.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('developer-web：按登出時伺服器回傳 500，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, dev } = await signInDeveloperToApps(page, mailpit)
  const state = await interceptLogout(page, {
    fulfill: (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: 'Internal Server Error', status: 500, detail: '登出服務暫時無法使用' }),
      }),
  })
  const tracker = await trackNavigationAndErrors(page)

  await dev.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/登出服務暫時無法使用|登出失敗/)
  await expect(page.getByRole('alert')).not.toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await dev.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('developer-web：按登出時伺服器回傳非 JSON 502 HTML，安全顯示錯誤並留在原頁，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, dev } = await signInDeveloperToApps(page, mailpit)
  const state = await interceptLogout(page, {
    fulfill: (route) =>
      route.fulfill({
        status: 502,
        contentType: 'text/html; charset=utf-8',
        body: '<html><body><h1>502 Bad Gateway</h1></body></html>',
      }),
  })
  const tracker = await trackNavigationAndErrors(page)

  await dev.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/登出失敗/)
  await expect(page.getByRole('alert')).not.toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await dev.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('admin-web：按登出時連線中斷，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, admin } = await signInAdminToApplications(page, mailpit)
  const state = await interceptLogout(page)
  const tracker = await trackNavigationAndErrors(page)

  await admin.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(ADMIN_APPS_URL)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(ADMIN_APPS_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await admin.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('admin-web：按登出時伺服器回傳 500，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, admin } = await signInAdminToApplications(page, mailpit)
  const state = await interceptLogout(page, {
    fulfill: (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: 'Internal Server Error', status: 500, detail: '登出服務暫時無法使用' }),
      }),
  })
  const tracker = await trackNavigationAndErrors(page)

  await admin.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/登出服務暫時無法使用|登出失敗/)
  await expect(page.getByRole('alert')).not.toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(ADMIN_APPS_URL)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(ADMIN_APPS_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await admin.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('member-web：按登出時連線中斷，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, member } = await signInMemberToProfile(page, mailpit)
  const state = await interceptLogout(page)
  const tracker = await trackNavigationAndErrors(page)

  await member.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await member.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('member-web：按登出時伺服器回傳 500，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, member } = await signInMemberToProfile(page, mailpit)
  const state = await interceptLogout(page, {
    fulfill: (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: 'Internal Server Error', status: 500, detail: '登出服務暫時無法使用' }),
      }),
  })
  const tracker = await trackNavigationAndErrors(page)

  await member.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/登出服務暫時無法使用|登出失敗/)
  await expect(page.getByRole('alert')).not.toContainText(CONNECTION_ERROR_TEXT)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.locator('header').getByText(email, { exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)
  await expectNoReload(page, tracker)

  state.restored = true
  await member.clickLogout()
  await expectLoggedOutToLoginPage(page)
  expect(state.requests).toBe(2)
})

test('admin-web：登出收到 401（後端已無會話）視為已登出，清空狀態並導回登入頁', async ({ page, mailpit }) => {
  const { admin } = await signInAdminToApplications(page, mailpit)
  // 清除瀏覽器 Session Cookie，使後端真實回傳 401（模擬他處已登出或全新 /setup 狀態）
  await page.context().clearCookies()

  const logoutResPromise = page.waitForResponse(
    (res) => res.url().includes('/api/v1/auth/logout') && res.request().method() === 'POST',
  )
  await admin.clickLogout()
  const logoutRes = await logoutResPromise
  expect(logoutRes.status()).toBe(401)

  await expectLoggedOutToLoginPage(page)
})

