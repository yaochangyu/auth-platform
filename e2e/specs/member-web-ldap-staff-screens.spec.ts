import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { PASSWORD, newEmail, registerAndActivate, login, enableEmailOtp } from '../support/member-flow'
import { promoteToAdmin } from '../support/db-helper'
import { seedLdapEmployee, isEmailVerifiedInDb } from '../support/ldap-helper'

const STAFF_PASSWORD = 'Staff@Ldap2026!'

test.describe('LDAP 員工帳號限制與驗證畫面（#141）', () => {
  test('員工帳號在會員中心隱藏社群綁定與變更 Email 入口', async ({ page }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    seedLdapEmployee({ email, password: STAFF_PASSWORD, emailVerified: true })

    await member.gotoLogin()
    await member.fillLoginForm(email, STAFF_PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/\/member$/)

    // 等待個人資料載入完成再斷言隱藏，避免假綠
    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    await expect(page.getByRole('link', { name: /已綁定的社群帳號/ })).toBeHidden()
    await expect(page.getByRole('link', { name: '編輯顯示名稱 →' })).toBeVisible()
    await expect(page.getByRole('link', { name: /登入 Email/ })).toBeHidden()
  })

  test('員工帳號在編輯頁隱藏變更 Email 表單，仍可修改顯示名稱', async ({ page }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    seedLdapEmployee({ email, password: STAFF_PASSWORD, emailVerified: true })

    await member.gotoLogin()
    await member.fillLoginForm(email, STAFF_PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/\/member$/)

    await member.gotoAccountEdit()
    await expect(page.locator('#displayName')).toHaveValue(email.split('@')[0])
    await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeHidden()
    await expect(page.locator('#newEmail')).toBeHidden()

    await page.locator('#displayName').fill('員工測試暱稱')
    await page.getByRole('button', { name: '儲存' }).click()
    await expect(page.getByText('顯示名稱已更新')).toBeVisible()
  })

  test('員工帳號直接進入 /social-identities 會導回會員中心', async ({ page }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    seedLdapEmployee({ email, password: STAFF_PASSWORD, emailVerified: true })

    await member.gotoLogin()
    await member.fillLoginForm(email, STAFF_PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/\/member$/)

    await page.goto('http://member.1111.com.tw:8080/social-identities')
    await expect(page).toHaveURL(/\/member$/)
    await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
  })

  test('一般資料庫會員在會員中心與編輯頁仍看得到社群綁定連結與變更 Email 表單（回歸保護）', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    await expect(page.getByRole('link', { name: /已綁定的社群帳號/ })).toBeVisible()
    await expect(page.getByRole('link', { name: '編輯顯示名稱與登入 Email →' })).toBeVisible()

    await member.gotoAccountEdit()
    await expect(page.locator('#displayName')).toHaveValue('E2E 測試員')
    await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeVisible()
    await expect(page.locator('#newEmail')).toBeVisible()
  })

  test('未驗證 Email 的員工登入後在會員中心看到驗證提示，可寄送驗證信並完成驗證（含 60 秒冷卻 429 提示）', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    seedLdapEmployee({ email, password: STAFF_PASSWORD, emailVerified: false })

    await member.gotoLogin()
    await member.fillLoginForm(email, STAFF_PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/\/member$/)

    await expect(page.getByText(/Email 尚未驗證/)).toBeVisible()
    const sendBtn = page.getByRole('button', { name: '寄送驗證信' })
    await expect(sendBtn).toBeVisible()

    await sendBtn.click()
    await expect(page.getByText(/已寄出|驗證信已寄/)).toBeVisible()
    await expect(sendBtn).toBeDisabled()

    // 重新整理後 60 秒內再次寄送應顯示 429 冷卻錯誤訊息
    await page.reload()
    await expect(page.getByText(/Email 尚未驗證/)).toBeVisible()
    await page.getByRole('button', { name: '寄送驗證信' }).click()
    await expect(page.getByRole('alert')).toContainText('驗證信寄送過於頻繁')

    const token = await mailpit.waitForToken(email, '請驗證您的員工信箱')
    await member.gotoVerifyEmail(token)
    await expect(page.getByText(/驗證成功|已完成/)).toBeVisible()

    // 驗證完成後回到會員中心不再顯示未驗證提示與寄送按鈕
    await member.gotoProfile()
    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    await expect(page.getByRole('button', { name: '寄送驗證信' })).toBeHidden()
    await expect(page.getByText(/Email 尚未驗證/)).toBeHidden()
    expect(isEmailVerifiedInDb(email)).toBe(true)
  })

  test('已驗證 Email 的員工登入後在會員中心不顯示未驗證提示與寄送驗證信按鈕（回歸保護）', async ({ page }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    seedLdapEmployee({ email, password: STAFF_PASSWORD, emailVerified: true })

    await member.gotoLogin()
    await member.fillLoginForm(email, STAFF_PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/\/member$/)

    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    await expect(page.getByRole('button', { name: '寄送驗證信' })).toBeHidden()
    await expect(page.getByText(/Email 尚未驗證/)).toBeHidden()
  })

  test('未啟用 2FA 的超級管理員在 member-web 進入受保護功能頁會導向 /two-factor，啟用後可正常進入', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    promoteToAdmin(email, 'super_admin')
    await login(member, email)

    for (const path of ['/connected-apps', '/devices', '/login-history', '/social-identities']) {
      await page.goto(`http://member.1111.com.tw:8080${path}`)
      await expect(page).toHaveURL(/\/two-factor/)
      await expect(page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()
    }

    await enableEmailOtp(member, mailpit, email)

    await Promise.all([
      page.waitForResponse((res) => res.url().includes('/api/v1/member/connected-apps') && res.status() === 200),
      page.goto('http://member.1111.com.tw:8080/connected-apps'),
    ])
    await expect(page).toHaveURL(/\/connected-apps$/)
    await expect(page.getByRole('heading', { name: '已連結的應用程式' })).toBeVisible()
  })

  test('目錄無法使用（503）時登入頁顯示錯誤訊息且仍停在 /login（回歸保護）', async ({ page }) => {
    const member = new MemberPage(page)
    await page.route('**/api/v1/auth/login', (route) =>
      route.fulfill({
        status: 503,
        contentType: 'application/problem+json',
        body: JSON.stringify({
          type: 'https://auth.1111.com.tw/errors/directory-unavailable',
          title: '目錄服務暫時無法使用，請稍後再試',
          status: 503,
        }),
      }),
    )

    await member.gotoLogin()
    await member.fillLoginForm('staff@1111.com.tw', PASSWORD)
    await member.submitLogin()

    await expect(page.getByRole('alert')).toContainText('目錄服務暫時無法使用，請稍後再試')
    await expect(page).toHaveURL(/\/login/)
  })

  test('非 two-factor-required 的 403 回應不導向 /two-factor 且仍可正常讀取錯誤訊息（回歸保護）', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await page.route('**/api/v1/member/connected-apps', (route) =>
      route.fulfill({
        status: 403,
        contentType: 'application/problem+json',
        body: JSON.stringify({
          type: 'https://auth.1111.com.tw/errors/forbidden-other',
          title: '您沒有存取此資源的權限',
          status: 403,
        }),
      }),
    )

    await page.goto('http://member.1111.com.tw:8080/connected-apps')
    await expect(page).toHaveURL(/\/connected-apps$/)
    await expect(page.getByText('您沒有存取此資源的權限')).toBeVisible()
  })
})
