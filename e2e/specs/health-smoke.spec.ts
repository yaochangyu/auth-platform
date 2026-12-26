import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { newEmail, seedAdmin } from '../support/member-flow'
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
  await seedAdmin(new MemberPage(page), mailpit)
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

// #145：signInAdmin 連續取兩個 Email 幾乎都落在同一毫秒，亂數相同時會重複註冊、拿到已用過的權杖
test('同一毫秒且亂數相同時 newEmail 仍不重複', () => {
  const { now } = Date
  const { random } = Math
  Date.now = () => 1
  Math.random = () => 0.5
  try {
    expect(newEmail()).not.toBe(newEmail())
  } finally {
    Date.now = now
    Math.random = random
  }
})
