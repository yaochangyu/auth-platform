import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { newEmail, registerAndActivate } from '../support/member-flow'
import { promoteToAdmin } from '../support/db-helper'
import { MAILPIT_URL } from '../support/mailpit-client'
import { SMSPIT_URL } from '../support/smspit-client'

test('會員中心首頁渲染登入介面', async ({ page }) => {
  await page.goto('http://member.1111.com.tw:8080/')
  await expect(page).toHaveTitle('會員中心')
  await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()
  await expect(page.locator('#email')).toBeVisible()
  await expect(page.locator('#password')).toBeVisible()
})

// 開發者／管理後台為受保護 SPA：未登入時經 Dogfooding PKCE 導向會員中心登入頁
async function expectRedirectToLogin(page: Page, url: string) {
  await page.goto(url)
  await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)
}

test('開發者後台未登入導向會員登入頁', async ({ page }) => {
  await expectRedirectToLogin(page, 'http://developer.1111.com.tw:8092/')
})

test('管理後台未登入導向會員登入頁', async ({ page, mailpit }) => {
  // 沒有任何管理員時 admin-web 會改導向 /setup（#107），先建立一位，避免相依其他測試的執行順序
  const email = newEmail()
  await registerAndActivate(new MemberPage(page), mailpit, email) // 只註冊啟用，不登入
  promoteToAdmin(email)
  await expectRedirectToLogin(page, 'http://admin.1111.com.tw:8093/')
})

// 走瀏覽器 page 才吃得到 --host-resolver-rules（request fixture 不會）
test('AuthServer discovery 端點回應 issuer', async ({ page }) => {
  const res = await page.goto('http://auth.1111.com.tw:8091/.well-known/openid-configuration')
  expect(res?.ok()).toBe(true)
  expect((await res!.json()).issuer).toBe('http://auth.1111.com.tw:8091/')
})

test('Mailpit 與 Smspit REST API 正常回應', async ({ request, mailpit, smspit }) => {
  expect((await request.get(`${MAILPIT_URL}/messages`)).ok()).toBe(true)
  expect((await request.get(`${SMSPIT_URL}/messages`)).ok()).toBe(true)
  expect(mailpit.clearMessages).toBeInstanceOf(Function)
  expect(smspit.clearMessages).toBeInstanceOf(Function)
})
