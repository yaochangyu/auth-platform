import type { Browser } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { newEmail, registerAndActivate, login, PASSWORD } from '../support/member-flow'

const MEMBER_BASE = 'http://member.1111.com.tw:8080'
const DEVELOPER_BASE = 'http://developer.1111.com.tw:8092'

async function expectNotShowingLoginForm(member: MemberPage) {
  await member.page.waitForLoadState('networkidle')
  await expect(member.page.getByRole('heading', { name: '會員登入' })).toBeHidden()
  await expect(member.page.locator('#email')).toBeHidden()
}

/** 透過未登入的臨時瀏覽器情境取得 developer-web PKCE 授權導向的 /login?returnUrl=... 網址 */
async function captureDeveloperLoginReturnUrl(browser: Browser): Promise<string> {
  const ctx = await browser.newContext()
  const page = await ctx.newPage()
  await page.goto(`${DEVELOPER_BASE}/`)
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login\?returnUrl=/)
  const url = new URL(page.url())
  const returnUrl = url.searchParams.get('returnUrl')
  await ctx.close()
  if (!returnUrl) {
    throw new Error(`未取得預期的 returnUrl，實際網址：${page.url()}`)
  }
  return returnUrl
}

test.describe('issue #135：已登入者進入登入頁時直接導走', () => {
  test('已登入會員進入 / 時直接導向會員首頁，不顯示登入表單', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.goto(`${MEMBER_BASE}/`)
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
    await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
    await expectNotShowingLoginForm(member)
  })

  test('已登入會員進入 /login（無 returnUrl）時直接導向會員首頁，不顯示登入表單', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await member.gotoLogin()
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
    await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
    await expectNotShowingLoginForm(member)
  })

  test('已登入會員進入 /login?returnUrl=/account/edit 時直接導向原目的地，不顯示登入表單', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.goto(`${MEMBER_BASE}/login?returnUrl=${encodeURIComponent('/account/edit')}`)
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/account\/edit$/)
    await expect(page.getByRole('heading', { name: '編輯會員資料' })).toBeVisible()
    await expectNotShowingLoginForm(member)
  })

  test('已登入會員進入帶授權 returnUrl 的 /login 時直接完成導向，不顯示登入表單', async ({ page, browser, mailpit }) => {
    const authReturnUrl = await captureDeveloperLoginReturnUrl(browser)

    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.goto(`${MEMBER_BASE}/login?returnUrl=${encodeURIComponent(authReturnUrl)}`)
    await expect(page).toHaveURL(/developer\.1111\.com\.tw:8092\/apps$/)
    await expect(page.locator('header nav span')).toHaveText(email)
    await expectNotShowingLoginForm(member)
  })

  test('未登入會員帶 returnUrl 進行授權流程時正常顯示登入表單，登入後完成導向', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)

    await page.goto(`${DEVELOPER_BASE}/`)
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login\?returnUrl=/)
    await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()

    await member.fillLoginForm(email, PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/developer\.1111\.com\.tw:8092\/apps$/)
    await expect(page.locator('header nav span')).toHaveText(email)
  })

  test('失敗路徑：已登入會員帶外部惡意 returnUrl 進入 /login 時退回會員首頁，不開放重導向', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.goto(`${MEMBER_BASE}/login?returnUrl=${encodeURIComponent('https://evil.example.com/phish')}`)
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
    await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
    await expectNotShowingLoginForm(member)
  })

  test('失敗路徑：已登入會員帶 /login 自身為 returnUrl 時不陷入重導向迴圈，改導向會員首頁', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.goto(`${MEMBER_BASE}/login?returnUrl=${encodeURIComponent('/login')}`)
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
    await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
    await expectNotShowingLoginForm(member)
  })

  test('失敗路徑：登出後（未登入狀態）進入 / 與 /login 維持顯示登入表單，不誤導向會員首頁', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await member.clickLogout()
    await expect(page).toHaveURL(/\/login$/)

    await page.goto(`${MEMBER_BASE}/`)
    await page.waitForLoadState('networkidle')
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login$/)
    await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()
    await expect(page.locator('#email')).toBeVisible()
  })
})
