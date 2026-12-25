import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { PASSWORD, newEmail, registerAndActivate, login, enableEmailOtp } from '../support/member-flow'
import { promoteToAdmin } from '../support/db-helper'
import {
  seedLdapEmployee,
  isEmailVerifiedInDb,
  stopOpenLdap,
  startOpenLdap,
} from '../support/ldap-helper'

const STAFF_PASSWORD = 'Staff@Ldap2026!'

test.describe('LDAP 員工帳號限制與驗證畫面（#141）', () => {
  test('員工帳號在會員中心與編輯頁隱藏社群綁定與變更 Email，直接訪問社群綁定頁也不顯示綁定與設密碼表單', async ({ page }) => {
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

    await member.gotoAccountEdit()
    await expect(page.locator('#displayName')).toHaveValue(email.split('@')[0])
    await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeHidden()
    await expect(page.locator('#newEmail')).toBeHidden()

    // 顯示名稱仍可正常修改
    await page.locator('#displayName').fill('員工測試暱稱')
    await page.getByRole('button', { name: '儲存' }).click()
    await expect(page.getByText('顯示名稱已更新')).toBeVisible()

    // 直接前往 /social-identities 也不應顯示綁定按鈕或設定密碼表單
    await page.goto('http://member.1111.com.tw:8080/social-identities')
    await expect(page.getByText('載入中...')).toBeHidden()
    await expect(page.getByRole('button', { name: /連結|解除綁定/ })).toHaveCount(0)
    await expect(page.getByRole('heading', { name: '設定密碼' })).toBeHidden()
  })

  test('一般資料庫會員在會員中心與編輯頁仍看得到社群綁定連結與變更 Email 表單（回歸保護）', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    await expect(page.getByRole('link', { name: /已綁定的社群帳號/ })).toBeVisible()

    await member.gotoAccountEdit()
    await expect(page.locator('#displayName')).toHaveValue('E2E 測試員')
    await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeVisible()
    await expect(page.locator('#newEmail')).toBeVisible()
  })

  test('未驗證 Email 的員工登入後在會員中心看到驗證提示，可寄送驗證信並完成驗證', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    seedLdapEmployee({ email, password: STAFF_PASSWORD, emailVerified: false })

    await member.gotoLogin()
    await member.fillLoginForm(email, STAFF_PASSWORD)
    await member.submitLogin()
    await expect(page).toHaveURL(/\/member$/)

    // 看到未驗證提示與寄送驗證信按鈕
    await expect(page.getByText(/Email 尚未驗證/)).toBeVisible()
    const sendBtn = page.getByRole('button', { name: '寄送驗證信' })
    await expect(sendBtn).toBeVisible()

    await sendBtn.click()
    await expect(page.getByText(/已寄出|驗證信已寄/)).toBeVisible()
    await expect(sendBtn).toBeDisabled()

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

    // 前往受 2FA 保護的頁面（/connected-apps 呼叫 GET /api/v1/member/apps 會回 403 two-factor-required）
    await page.goto('http://member.1111.com.tw:8080/connected-apps')
    await expect(page).toHaveURL(/\/two-factor/)
    await expect(page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()

    // 啟用 Email OTP 後即可正常進入 /connected-apps
    await enableEmailOtp(member, mailpit, email)
    await page.goto('http://member.1111.com.tw:8080/connected-apps')
    await expect(page).toHaveURL(/\/connected-apps$/)
    await expect(page.getByRole('heading', { name: '已連結的應用程式' })).toBeVisible()
  })

  test('OpenLDAP 目錄無法使用時員工登入顯示 503 錯誤訊息，一般資料庫會員登入不受影響', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const staffEmail = newEmail()
    const dbEmail = newEmail()
    seedLdapEmployee({ email: staffEmail, password: STAFF_PASSWORD, emailVerified: true })
    await registerAndActivate(member, mailpit, dbEmail)

    stopOpenLdap()
    try {
      // 員工登入應顯示 503 目錄無法使用訊息
      await member.gotoLogin()
      await member.fillLoginForm(staffEmail, STAFF_PASSWORD)
      await member.submitLogin()
      await expect(page.getByRole('alert')).toContainText('目錄服務暫時無法使用，請稍後再試')

      // 一般資料庫會員仍可正常登入
      await member.gotoLogin()
      await member.fillLoginForm(dbEmail, PASSWORD)
      await member.submitLogin()
      await expect(page).toHaveURL(/\/member$/)
    } finally {
      startOpenLdap()
    }
  })
})
