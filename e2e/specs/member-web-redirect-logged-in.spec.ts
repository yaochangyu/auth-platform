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

  test('已登入會員進入帶授權 returnUrl 的 /login 時直接完成導向，不顯示登入表單', async ({ page, mailpit }) => {
    await page.goto(`${DEVELOPER_BASE}/`)
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login\?returnUrl=/)
    const loginUrl = page.url()

    // 同一個 context 開第二分頁完成登入：共用 Cookie，且保留 page 的 sessionStorage PKCE state/verifier
    const tab = await page.context().newPage()
    const member = new MemberPage(tab)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.goto(loginUrl)
    await expect(page).toHaveURL(/developer\.1111\.com\.tw:8092\/apps$/)
    await expect(page.locator('header nav span')).toHaveText(email)
    await expectNotShowingLoginForm(new MemberPage(page))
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

  test('確認登入狀態期間不閃現登入表單', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    let releaseProfile!: () => void
    const profileHeld = new Promise<void>((resolve) => {
      releaseProfile = resolve
    })
    let notifyRequested!: () => void
    const profileRequested = new Promise<void>((resolve) => {
      notifyRequested = resolve
    })

    await page.route('**/api/v1/member/profile', async (route) => {
      notifyRequested()
      await profileHeld
      await route.continue()
    })

    const nav = page.goto(`${MEMBER_BASE}/login`)
    await profileRequested
    await expect(page.locator('#email')).toHaveCount(0)

    releaseProfile()
    await nav
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
    await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  })

  test('失敗路徑：profile 請求網路失敗時仍顯示登入表單', async ({ page }) => {
    await page.route('**/api/v1/member/profile', (route) => route.abort())
    await page.goto(`${MEMBER_BASE}/login`)
    await page.waitForLoadState('networkidle')
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login$/)
    await expect(page.getByText('無法連線，請檢查網路後再試一次')).toBeVisible()
    await expect(page.getByRole('button', { name: '重試', exact: true })).toBeVisible()
    await expect(page.getByRole('heading', { name: '會員登入' })).toBeVisible()
    await expect(page.locator('#email')).toBeVisible()
  })

  test('失敗路徑：已登入會員帶外部惡意 returnUrl 進入 /login 時退回會員首頁，不開放重導向', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const evilUrls = [
      'https://evil.example.com/phish',
      '//evil.example.com',
      '/\\evil.example.com',
      'https://1111.com.tw.evil.example.com',
      'javascript:alert(1)',
    ]

    for (const evil of evilUrls) {
      await page.goto(`${MEMBER_BASE}/login?returnUrl=${encodeURIComponent(evil)}`)
      await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
      await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
      await expectNotShowingLoginForm(member)
    }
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

    await member.gotoLogin()
    await page.waitForLoadState('networkidle')
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login$/)
    await expect(page.locator('#email')).toBeVisible()
  })
})
