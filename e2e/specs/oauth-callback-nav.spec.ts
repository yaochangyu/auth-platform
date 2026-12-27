import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

/** 扣住符合 pattern 的請求回應直到呼叫 release()，回傳 intercepted Promise 與 release 函式 */
async function holdRequest(page: Page, pattern: string) {
  let markIntercepted!: () => void
  const intercepted = new Promise<void>((resolve) => {
    markIntercepted = resolve
  })
  let release!: () => void
  const released = new Promise<void>((resolve) => {
    release = resolve
  })

  await page.route(pattern, async (route) => {
    markIntercepted()
    await released
    await route.continue()
  })

  return { intercepted, release }
}

async function signInAsAdmin(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)
}

async function signInDeveloper(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
}

test('admin-web：登入回呼扣住 /connect/token 期間不顯示導覽連結，放行後顯示並可點選停在所選頁面', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const token = await holdRequest(page, '**/connect/token')

  await new AdminPage(page).gotoApplications()
  await token.intercepted

  await expect(page).toHaveURL(/\/oauth\/callback/)
  await expect(page.getByText('登入中...')).toBeVisible()
  await expect(page.locator('header nav').getByRole('link')).toHaveCount(0)
  await expect(page.locator('header nav').getByText('管理後台', { exact: true })).toBeVisible()

  token.release()

  await expect(page.getByText('登入中...')).toHaveCount(0)
  await expect(page).toHaveURL(/\/applications$/)

  const membersLink = new AdminPage(page).getNavMembersLink()
  await expect(membersLink).toBeVisible()
  await membersLink.click()

  await expect(page).toHaveURL(/\/members$/)
  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()
})

test('admin-web：登入回呼扣住 /connect/userinfo 期間不顯示導覽連結，放行後顯示並可點選停在所選頁面', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const userinfo = await holdRequest(page, '**/connect/userinfo')

  await new AdminPage(page).gotoApplications()
  await userinfo.intercepted

  await expect(page).toHaveURL(/\/oauth\/callback/)
  await expect(page.getByText('登入中...')).toBeVisible()
  // 登出按鈕可見代表 isAuthenticated 已為 true，確認扣住的是換票完成之後
  await expect(page.locator('header nav').getByRole('button', { name: '登出' })).toBeVisible()
  await expect(page.locator('header nav').getByRole('link')).toHaveCount(0)
  await expect(page.locator('header nav').getByText('管理後台', { exact: true })).toBeVisible()

  userinfo.release()

  await expect(page.getByText('登入中...')).toHaveCount(0)
  await expect(page).toHaveURL(/\/applications$/)

  const membersLink = new AdminPage(page).getNavMembersLink()
  await expect(membersLink).toBeVisible()
  await membersLink.click()

  await expect(page).toHaveURL(/\/members$/)
  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()
})

test('admin-web：登入回呼換票失敗時顯示錯誤與重新登入按鈕，且導覽列仍沒有連結', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  await page.route('**/connect/token', (route) => route.abort('failed'))

  await new AdminPage(page).gotoApplications()

  await expect(page).toHaveURL(/\/oauth\/callback/)
  await expect(page.getByText('無法取得存取權杖，請重新登入。')).toBeVisible()
  await expect(page.getByRole('button', { name: '重新登入' })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
  await expect(page.locator('header nav').getByRole('link')).toHaveCount(0)
  await expect(page.locator('header nav').getByText('管理後台', { exact: true })).toBeVisible()
})

test('admin-web：登入後的一般頁面導覽連結照常顯示', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const admin = new AdminPage(page)

  await admin.gotoApplications()
  await expect(page).toHaveURL(/\/applications$/)
  await expect(page.getByRole('heading', { name: '全平台應用程式', exact: true })).toBeVisible()

  const nav = page.locator('header nav')
  await expect(nav.getByRole('link', { name: '應用程式' })).toBeVisible()
  await expect(nav.getByRole('link', { name: '會員' })).toBeVisible()
  await expect(nav.getByRole('link', { name: '稽核紀錄' })).toBeVisible()
  await expect(nav.getByRole('link', { name: '寄送失敗' })).toBeVisible()
})

test('developer-web：登入回呼扣住 /connect/token 期間不顯示導覽連結，放行後顯示並可點選停在所選頁面', async ({ page, mailpit }) => {
  await signInDeveloper(page, mailpit)
  const token = await holdRequest(page, '**/connect/token')

  await new DeveloperPage(page).gotoNewApp()
  await token.intercepted

  await expect(page).toHaveURL(/\/oauth\/callback/)
  await expect(page.getByText('登入中...')).toBeVisible()
  await expect(page.locator('header nav').getByRole('link')).toHaveCount(0)
  await expect(page.locator('header nav').getByText('開發者後台', { exact: true })).toBeVisible()

  token.release()

  await expect(page.getByText('登入中...')).toHaveCount(0)
  await expect(page).toHaveURL(/\/apps\/new$/)

  const homeLink = page.locator('header nav').getByRole('link', { name: '開發者後台' })
  await expect(homeLink).toBeVisible()
  await homeLink.click()

  await expect(page).toHaveURL(/\/apps$/)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
})

test('developer-web：登入回呼扣住 /connect/userinfo 期間不顯示導覽連結，放行後顯示並可點選停在所選頁面', async ({ page, mailpit }) => {
  await signInDeveloper(page, mailpit)
  const userinfo = await holdRequest(page, '**/connect/userinfo')

  await new DeveloperPage(page).gotoNewApp()
  await userinfo.intercepted

  await expect(page).toHaveURL(/\/oauth\/callback/)
  await expect(page.getByText('登入中...')).toBeVisible()
  // 登出按鈕可見代表 isAuthenticated 已為 true，確認扣住的是換票完成之後
  await expect(page.locator('header nav').getByRole('button', { name: '登出' })).toBeVisible()
  await expect(page.locator('header nav').getByRole('link')).toHaveCount(0)
  await expect(page.locator('header nav').getByText('開發者後台', { exact: true })).toBeVisible()

  userinfo.release()

  await expect(page.getByText('登入中...')).toHaveCount(0)
  await expect(page).toHaveURL(/\/apps\/new$/)

  const homeLink = page.locator('header nav').getByRole('link', { name: '開發者後台' })
  await expect(homeLink).toBeVisible()
  await homeLink.click()

  await expect(page).toHaveURL(/\/apps$/)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
})

test('developer-web：登入回呼換票失敗時顯示錯誤與重新登入按鈕，且導覽列仍沒有連結', async ({ page, mailpit }) => {
  await signInDeveloper(page, mailpit)
  await page.route('**/connect/token', (route) => route.abort('failed'))

  await new DeveloperPage(page).gotoApps()

  await expect(page).toHaveURL(/\/oauth\/callback/)
  await expect(page.getByText('無法取得存取權杖，請重新登入。')).toBeVisible()
  await expect(page.getByRole('button', { name: '重新登入' })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
  await expect(page.locator('header nav').getByRole('link')).toHaveCount(0)
  await expect(page.locator('header nav').getByText('開發者後台', { exact: true })).toBeVisible()
})

test('developer-web：登入後的一般頁面導覽連結照常顯示', async ({ page, mailpit }) => {
  await signInDeveloper(page, mailpit)
  const dev = new DeveloperPage(page)

  await dev.gotoApps()
  await expect(page).toHaveURL(/\/apps$/)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()

  await expect(page.locator('header nav').getByRole('link', { name: '開發者後台' })).toBeVisible()
})
