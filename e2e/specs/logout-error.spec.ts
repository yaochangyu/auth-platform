import type { Page, Route } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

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

async function signInDeveloperToApps(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const dev = new DeveloperPage(page)
  await dev.gotoApps()
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header nav span')).toHaveText(email)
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
  await expect(page.locator('header nav span').last()).toHaveText(email)
  return { email, admin }
}

async function signInMemberToProfile(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.locator('header')).toContainText(email)
  return { email, member }
}

test('developer-web：按登出時連線中斷，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, dev } = await signInDeveloperToApps(page, mailpit)
  const state = await interceptLogout(page)

  await dev.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/無法連線|登出失敗/)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header nav span')).toHaveText(email)
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  // 不自動重送登出也不自動重新登入
  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)

  state.restored = true
  await dev.clickLogout()
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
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

  await dev.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
  await expect(page.locator('header nav span')).toHaveText(email)
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(DEVELOPER_APPS_URL)

  state.restored = true
  await dev.clickLogout()
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
  expect(state.requests).toBe(2)
})

test('admin-web：按登出時連線中斷，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email } = await signInAdminToApplications(page, mailpit)
  const state = await interceptLogout(page)

  await page.getByRole('button', { name: '登出' }).click()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/無法連線|登出失敗/)
  await expect(page).toHaveURL(ADMIN_APPS_URL)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.locator('header nav span').last()).toHaveText(email)
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(ADMIN_APPS_URL)

  state.restored = true
  await page.getByRole('button', { name: '登出' }).click()
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
  expect(state.requests).toBe(2)
})

test('admin-web：按登出時伺服器回傳 500，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email } = await signInAdminToApplications(page, mailpit)
  const state = await interceptLogout(page, {
    fulfill: (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/problem+json',
        body: JSON.stringify({ title: 'Internal Server Error', status: 500, detail: '登出服務暫時無法使用' }),
      }),
  })

  await page.getByRole('button', { name: '登出' }).click()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page).toHaveURL(ADMIN_APPS_URL)
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.locator('header nav span').last()).toHaveText(email)
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(ADMIN_APPS_URL)

  state.restored = true
  await page.getByRole('button', { name: '登出' }).click()
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
  expect(state.requests).toBe(2)
})

test('member-web：按登出時連線中斷，留在原頁並顯示錯誤，恢復後再按一次可成功登出', async ({ page, mailpit }) => {
  const { email, member } = await signInMemberToProfile(page, mailpit)
  const state = await interceptLogout(page)

  await member.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('alert')).toContainText(/無法連線|登出失敗/)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.locator('header')).toContainText(email)
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)

  state.restored = true
  await member.clickLogout()
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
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

  await member.clickLogout()

  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  await expect(page.locator('header')).toContainText(email)
  await expect(page.getByRole('button', { name: '登出' })).toBeEnabled()

  await page.waitForTimeout(1500)
  expect(state.requests).toBe(1)
  await expect(page).toHaveURL(MEMBER_PROFILE_URL)

  state.restored = true
  await member.clickLogout()
  await expect(page).toHaveURL(MEMBER_LOGIN_URL)
  expect(state.requests).toBe(2)
})
