import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

type Failure = 'abort' | '404' | 'html'

/** 攔截符合樣式的頁面程式檔（含雜湊檔名），回傳請求計數與恢復開關 */
async function interceptChunk(page: Page, pattern: string, failure: Failure, shouldFail: (n: number) => boolean) {
  const state = { requests: 0, restored: false }
  await page.route(pattern, async (route) => {
    state.requests += 1
    if (state.restored || !shouldFail(state.requests)) return route.continue()
    if (failure === 'abort') return route.abort('failed')
    return route.fulfill({
      status: failure === '404' ? 404 : 200,
      contentType: 'text/html',
      body: '<!doctype html><div id="app"></div>',
    })
  })
  return state
}

/** 記錄主框架導頁網址與 /connect/token 換票授權碼，需於前置登入完成後呼叫 */
function trackNavigation(page: Page) {
  const seen = { documents: [] as string[], codes: [] as string[] }
  page.on('request', (r) => {
    if (r.isNavigationRequest() && r.frame() === page.mainFrame()) seen.documents.push(r.url())
    if (r.method() === 'POST' && r.url().endsWith('/connect/token')) {
      seen.codes.push(new URLSearchParams(r.postData() ?? '').get('code') ?? '')
    }
  })
  return seen
}

/** 持續失敗時：確認錯誤提示、剛好 2 次請求且不繼續重載，解除攔截後按下重新載入可恢復 */
async function expectContinuousFailureAndManualReload(
  page: Page,
  state: { requests: number; restored: boolean },
  expectedUrl: RegExp,
  expectedHeading: string,
) {
  await expect(page.getByRole('alert')).toBeVisible()
  const reloadButton = page.getByRole('button', { name: '重新載入', exact: true })
  await expect(reloadButton).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
  expect(state.requests).toBe(2)

  await page.waitForTimeout(2000)
  expect(state.requests).toBe(2)

  state.restored = true
  await reloadButton.click()
  await expect(page).toHaveURL(expectedUrl)
  await expect(page.getByRole('heading', { name: expectedHeading, exact: true })).toBeVisible()
  expect(state.requests).toBe(3)
}

function assertUniqueCallbackAndCodes(seen: { documents: string[]; codes: string[] }, expectedCount?: number) {
  const callbackUrls = seen.documents.filter((u) => new URL(u).pathname === '/oauth/callback')
  expect(new Set(callbackUrls).size).toBe(callbackUrls.length)
  expect(new Set(seen.codes).size).toBe(seen.codes.length)
  if (expectedCount !== undefined) {
    expect(callbackUrls).toHaveLength(expectedCount)
    expect(seen.codes).toHaveLength(expectedCount)
  }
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
}

test('admin-web：登入回呼後切換至會員頁，程式檔失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const nav = trackNavigation(page)
  const state = await interceptChunk(page, '**/assets/MembersView-*.js', 'abort', (n) => n === 1)

  await new AdminPage(page).gotoMembers()

  await expect(page).toHaveURL(/\/members$/)
  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
  expect(state.requests).toBe(2)
  assertUniqueCallbackAndCodes(nav, 2)
})

test('admin-web：登入回呼後切換至會員頁，程式檔持續失敗時停止重載並顯示錯誤與重新載入', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const nav = trackNavigation(page)
  const state = await interceptChunk(page, '**/assets/MembersView-*.js', 'abort', () => true)

  await new AdminPage(page).gotoMembers()

  await expectContinuousFailureAndManualReload(page, state, /\/members$/, '會員')
  assertUniqueCallbackAndCodes(nav)
})

test('admin-web：目標網址的查詢參數在自動重載恢復後保留', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const state = await interceptChunk(page, '**/assets/AuditLogsView-*.js', 'abort', (n) => n === 1)
  const targetId = '11111111-1111-1111-1111-111111111111'

  await new AdminPage(page).gotoAuditLogs({ targetId })

  await expect(page).toHaveURL(new RegExp(`/audit-logs\\?targetId=${targetId}$`))
  await expect(page.locator('#targetId')).toHaveValue(targetId)
  expect(state.requests).toBe(2)
})

test('admin-web：回呼頁自己的程式檔失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const nav = trackNavigation(page)
  const state = await interceptChunk(page, '**/assets/OAuthCallbackView-*.js', 'abort', (n) => n === 1)

  await new AdminPage(page).gotoMembers()

  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()
  expect(state.requests).toBe(2)
  expect(new Set(nav.codes).size).toBe(nav.codes.length)
  expect(nav.codes.length).toBeGreaterThanOrEqual(1)
})

test('admin-web：登入回呼換票連線失敗時顯示錯誤與重新登入按鈕', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  await page.route('**/connect/token', (route) => route.abort('failed'))

  await new AdminPage(page).gotoMembers()

  await expect(page.getByText('無法取得存取權杖，請重新登入。')).toBeVisible()
  await expect(page.getByRole('button', { name: '重新登入' })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
})

test('developer-web：切換至申請新應用頁，程式檔 404 失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const state = await interceptChunk(page, '**/assets/ApplicationCreateView-*.js', '404', (n) => n === 1)

  await page.getByRole('link', { name: '申請新應用' }).click()

  await expect(page).toHaveURL(/\/apps\/new$/)
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('developer-web：切換至申請新應用頁，程式檔 404 持續失敗時停止重載並顯示錯誤與重新載入', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const state = await interceptChunk(page, '**/assets/ApplicationCreateView-*.js', '404', () => true)

  await page.getByRole('link', { name: '申請新應用' }).click()

  await expectContinuousFailureAndManualReload(page, state, /\/apps\/new$/, '申請新應用程式')
})

test('developer-web：離線切頁時不重新載入，直接顯示錯誤與重新載入按鈕，恢復後可手動載入', async ({ page, context, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const nav = trackNavigation(page)

  await context.setOffline(true)
  await page.getByRole('link', { name: '申請新應用' }).click()

  await expect(page.getByRole('alert')).toBeVisible()
  const reloadButton = page.getByRole('button', { name: '重新載入', exact: true })
  await expect(reloadButton).toBeVisible()
  expect(nav.documents).toHaveLength(0)

  await context.setOffline(false)
  await reloadButton.click()
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()
})

test('developer-web：非程式檔的導頁錯誤不可重新載入', async ({ page }) => {
  await page.addInitScript(() => {
    ;(window as unknown as { __digestRejected?: boolean }).__digestRejected = false
    crypto.subtle.digest = async () => {
      ;(window as unknown as { __digestRejected?: boolean }).__digestRejected = true
      throw new TypeError('Failed to fetch')
    }
  })
  const nav = trackNavigation(page)

  await new DeveloperPage(page).gotoApps()

  await expect.poll(() => page.evaluate(() => (window as unknown as { __digestRejected?: boolean }).__digestRejected)).toBe(true)
  await page.waitForTimeout(2000)
  expect(nav.documents).toHaveLength(1)
  await expect(page.getByRole('alert')).toHaveCount(0)
})

test('developer-web：登入回呼換票連線失敗時顯示錯誤與重新登入按鈕', async ({ page, mailpit }) => {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  await page.route('**/connect/token', (route) => route.abort('failed'))

  await new DeveloperPage(page).gotoApps()

  await expect(page.getByText('無法取得存取權杖，請重新登入。')).toBeVisible()
  await expect(page.getByRole('button', { name: '重新登入' })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
})

test('member-web：切換至登入中的裝置頁，程式檔回傳 html 失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptChunk(page, '**/assets/DevicesView-*.js', 'html', (n) => n === 1)

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()

  await expect(page).toHaveURL(/\/devices$/)
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('member-web：切換至登入中的裝置頁，程式檔回傳 html 持續失敗時停止重載並顯示錯誤與重新載入', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const state = await interceptChunk(page, '**/assets/DevicesView-*.js', 'html', () => true)

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()

  await expectContinuousFailureAndManualReload(page, state, /\/devices$/, '登入中的裝置')
})

test('member-web：成功載入後下次失敗可再自動重試一次，手動重載仍失敗不可迴圈', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const member = new MemberPage(page)
  const state = await interceptChunk(page, '**/assets/DevicesView-*.js', 'html', (n) => n !== 2 && n !== 4)

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
  expect(state.requests).toBe(2)

  await member.gotoProfile()
  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
  expect(state.requests).toBe(4)

  await member.gotoProfile()
  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()
  await expect(page.getByRole('alert')).toBeVisible()
  const reloadButton = page.getByRole('button', { name: '重新載入', exact: true })
  await expect(reloadButton).toBeVisible()
  expect(state.requests).toBe(6)

  await reloadButton.click()
  await expect.poll(() => state.requests).toBe(7)
  await expect(page.getByRole('alert')).toBeVisible()
  await page.waitForTimeout(2000)
  expect(state.requests).toBe(7)
})

test('三個前端的 index.html 皆設定 Cache-Control: no-cache', async ({ page }) => {
  const urls = [
    'http://member.1111.com.tw:8080/login',
    'http://developer.1111.com.tw:8092/oauth/callback',
    'http://admin.1111.com.tw:8093/oauth/callback',
  ]
  for (const url of urls) {
    const response = await page.goto(url)
    expect(response?.headers()['cache-control']).toContain('no-cache')
  }
})

test('admin-web：回呼頁程式檔持續失敗時，sessionStorage 只記錄路徑且不含授權碼', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  await interceptChunk(page, '**/assets/OAuthCallbackView-*.js', 'abort', () => true)

  await new AdminPage(page).gotoMembers()

  await expect(page.getByRole('alert')).toBeVisible()
  const serialized = await page.evaluate(() => JSON.stringify(Object.entries(sessionStorage)))
  expect(serialized).toContain('/oauth/callback')
  expect(serialized).not.toContain('code=')
  expect(serialized).not.toContain('state=')
})

test('admin-web：回呼頁奇數次失敗且會員頁持續失敗時，不無限重載', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  await interceptChunk(page, '**/assets/OAuthCallbackView-*.js', 'abort', (n) => n % 2 === 1)
  const members = await interceptChunk(page, '**/assets/MembersView-*.js', 'abort', () => true)

  await new AdminPage(page).gotoMembers()

  await expect(page.getByRole('alert')).toBeVisible()
  expect(members.requests).toBe(2)
  await page.waitForTimeout(2000)
  expect(members.requests).toBe(2)
})

test('member-web：sessionStorage 無法使用且程式檔失敗時，直接顯示錯誤且不重載', async ({ page }) => {
  await page.addInitScript(() => {
    Object.defineProperty(window, 'sessionStorage', {
      configurable: true,
      get() {
        throw new DOMException('Blocked', 'SecurityError')
      },
    })
  })
  const state = await interceptChunk(page, '**/assets/ForgotPasswordView-*.js', 'html', () => true)

  await new MemberPage(page).gotoLogin()
  await page.getByRole('link', { name: '忘記密碼？' }).click()

  await expect(page.getByRole('alert')).toBeVisible()
  expect(state.requests).toBe(1)
})

test('member-web：網址帶片段識別符號時，程式檔失敗一次仍可自動重載恢復', async ({ page }) => {
  const state = await interceptChunk(page, '**/assets/ForgotPasswordView-*.js', 'html', (n) => n === 1)

  await page.goto('http://member.1111.com.tw:8080/forgot-password#x')

  await expect(page).toHaveURL(/\/forgot-password#x$/)
  await expect(page.getByRole('heading', { name: '忘記密碼' })).toBeVisible()
  expect(state.requests).toBe(2)
})

test('developer-web：離線錯誤顯示後恢復連線，點目前頁面的開發者後台連結可回到列表', async ({ page, context, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)

  await context.setOffline(true)
  await page.getByRole('link', { name: '申請新應用' }).click()
  await expect(page.getByRole('alert')).toBeVisible()

  await context.setOffline(false)
  await page.getByRole('link', { name: '開發者後台' }).click()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
})
