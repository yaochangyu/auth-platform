import type { Browser, Page } from '@playwright/test'
import type { MailpitClient } from '../support/mailpit-client'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { promoteToAdmin } from '../support/db-helper'
import { newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'

test.use({ permissions: ['clipboard-read', 'clipboard-write'] })

/** 以會員身分登入（SSO Cookie），再進開發者後台 */
async function signedInDeveloper(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const dev = new DeveloperPage(page)
  await dev.gotoApps()
  await expect(page).toHaveURL(/developer\.1111\.com\.tw:8092\/apps$/)
  return { dev, email }
}

/** 送出應用申請（待審核）並回傳 id */
async function createApp(dev: DeveloperPage, email: string, name = `E2E 應用 ${Date.now()}`) {
  await dev.gotoNewApp()
  await dev.fillAppForm({ name, description: 'E2E 測試用應用', contactEmail: email, clientType: 'Public' })
  await dev.submitAppForm()
  await dev.page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  return { id: dev.page.url().split('/').pop()!, name }
}

/** 以另一個瀏覽器情境的平台管理員，走管理後台核准上線 */
async function approveApp(browser: Browser, mailpit: MailpitClient, id: string) {
  const context = await browser.newContext()
  const page = await context.newPage()
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit) // 關閉 /setup；實際登入者維持 admin，不必處理 2FA
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email) // 須在登入前：role 於換票時寫入 Token
  await login(member, email)
  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
  await context.close()
}

test('SSO 身分延續：免輸入帳密且導覽列顯示會員 Email', async ({ page, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  await expect(page.locator('header nav span')).toHaveText(email)
  expect(await dev.getNavIdentity()).toBe(email)
})

test('送出應用申請顯示待審核，核准後於列表顯示啟用中', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id, name } = await createApp(dev, email)
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()

  await dev.gotoApps()
  const row = page.getByRole('link', { name: new RegExp(name) })
  await expect(row).toBeVisible()
  await expect(row.getByText('待審核', { exact: true })).toBeVisible()

  await approveApp(browser, mailpit, id)
  await dev.gotoApps()
  await expect(row.getByText('啟用中', { exact: true })).toBeVisible()
})

test('OAuth 設定儲存', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)
  await dev.gotoOAuth(id)
  await dev.fillOAuthForm({ redirectUri: 'https://example.com/callback', clientType: 'Confidential' })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
  // 類型已切為 Confidential：Secret 區塊隨之出現
  await expect(page.getByRole('button', { name: '產生新 Secret' })).toBeVisible()
})

test('Client Secret 發行、明文警告與複製', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)
  await dev.gotoOAuth(id)
  await dev.fillOAuthForm({ redirectUri: 'https://example.com/callback', clientType: 'Confidential' })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
  await dev.issueSecret()
  await expect(page.getByRole('alert')).toContainText('請立即複製並妥善保存')
  const secret = await dev.getIssuedSecretText()
  expect(secret.length).toBeGreaterThan(10)

  await dev.copySecret()
  await expect(page.getByRole('button', { name: '已複製' })).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(secret)

  await dev.dismissSecret()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(page.getByText('使用中', { exact: true })).toBeVisible()
})

test('API Key 發行：ak_test_ 前綴與明文警告', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)
  await dev.gotoApiKeys(id)
  const keyName = `E2E key ${Date.now()}`
  // 後端 API Key 允許範疇僅 profile、email，無 developer_api
  await dev.fillApiKeyForm({ name: keyName, environment: 'Test', scopes: ['profile'] })
  await dev.submitApiKeyForm()

  await expect(page.getByRole('alert')).toContainText('請立即複製並妥善保存')
  const apiKey = await dev.getIssuedApiKeyText()
  expect(apiKey.startsWith('ak_test_')).toBe(true)

  await dev.copyApiKey()
  await expect(page.getByRole('button', { name: '已複製' })).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(apiKey)

  await dev.dismissApiKey()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(page.getByText(keyName)).toBeVisible()
})

test('開發者後台跨站登出（Single Sign-Out）：撤銷 SSO Session 並使會員中心失效', async ({ page, mailpit }) => {
  const { dev } = await signedInDeveloper(page, mailpit)

  await page.getByRole('button', { name: '登出' }).click()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)

  // SSO Session 已撤銷：前往會員中心受保護頁應被導向登入頁
  await new MemberPage(page).gotoProfile()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login\?returnUrl=\/member/)

  // 重新前往開發者後台亦須重新登入
  await dev.gotoApps()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)
})

test('會員中心登出後，開發者後台無法以 SSO 免密登入', async ({ page, mailpit }) => {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await member.clickLogout()
  await expect(page).toHaveURL(/\/login$/)

  await new DeveloperPage(page).gotoApps()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)
})
