import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { PASSWORD, newEmail, newPhone } from '../support/member-flow'
import { e2ePort } from '../support/isolation-guard'
import { Director, saveScenarioVideo } from './director'

const BASE = 'http://member.1111.com.tw:8080'

test('S1：會員註冊、資料管理與雙軌登入', async ({ page, mailpit, smspit }) => {
  const director = new Director(page, 'S1', 6, '會員')
  await director.init()

  const member = new MemberPage(page)
  const email = newEmail()
  const phone = newPhone()
  const mailpitUiUrl = `http://127.0.0.1:${e2ePort('E2E_MAILPIT_PORT')}`

  // 步驟 1：Email 註冊
  await member.gotoRegister()
  await director.step(1, '會員', '輸入 Email 進行會員註冊')
  await expect(page.locator('#email')).toBeVisible()
  await member.fillRegisterForm(email)
  await director.pause(1200)
  await member.submitRegister()
  await expect(page.getByText('請到信箱收信，依信中說明完成下一步。')).toBeVisible()
  await director.pause(1300)

  // 步驟 2：開啟 Mailpit 檢視驗證信並完成啟用（設定密碼與暱稱）
  await director.step(2, '會員', '開啟 Mailpit 檢視驗證信並設定密碼與暱稱')
  const token = await mailpit.waitForToken(email, '請驗證您的會員信箱')
  await page.goto(mailpitUiUrl)
  await director.pause(1300)

  await page.goto(`${BASE}/register/complete?token=${token}`)
  await expect(page.locator('#displayName')).toBeVisible()
  await member.fillCompleteRegisterForm({ displayName: '王小明', password: PASSWORD })
  await director.pause(1200)
  await member.submitCompleteRegister()
  await expect(page.getByText('會員狀態：Active')).toBeVisible()
  await director.pause(1400)

  // 步驟 3：登入會員中心
  await director.step(3, '會員', '以 Email 與密碼登入會員中心')
  await member.gotoLogin()
  await member.fillLoginForm(email, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
  expect((await member.getProfileData()).status).toBe('Active')
  await director.pause(1500)

  // 步驟 4：補填個人資料（顯示名稱＋Write-Once 生日設定後鎖定）
  await director.step(4, '會員', '補填個人資料與 Write-Once 生日保護')
  await member.gotoAccountEdit()
  await expect(page.getByRole('heading', { name: '編輯會員資料' })).toBeVisible()
  await page.locator('#displayName').fill('王小明（已補填）')
  await page.locator('form', { hasText: '顯示名稱' }).getByRole('button', { name: '儲存' }).click()
  await expect(page.getByText(/已更新/)).toBeVisible()

  const firstBirthday = await member.api('PATCH', '/api/v1/member/profile', { birthday: '1995-05-20' })
  expect(firstBirthday.status).toBe(200)
  const lockedBirthday = await member.api('PATCH', '/api/v1/member/profile', { birthday: '1990-01-01' })
  expect(lockedBirthday.status).toBe(409)
  await director.pause(1400)

  // 步驟 5：綁定手機並於 SMSpit 取得 6 碼 OTP 驗證
  await director.step(5, '會員', '綁定手機並於 SMSpit 取得 6 碼 OTP 驗證')
  const phoneForm = page.locator('form', { hasText: /手機號碼/ })
  await phoneForm.getByLabel(/新手機號碼|手機號碼/).fill(phone)
  await phoneForm.getByRole('button', { name: /寄出.*驗證碼|寄送驗證碼|發送驗證碼/ }).click()
  const otp = await smspit.waitForOtp(phone)
  await phoneForm.getByLabel(/簡訊驗證碼|驗證碼/).fill(otp)
  await phoneForm.getByLabel(/目前密碼/).fill(PASSWORD)
  await Promise.all([
    page.waitForResponse((r) => r.url().includes('/api/v1/member/phone') && r.status() === 200),
    phoneForm.getByRole('button', { name: /變更手機|綁定手機|確認變更|儲存/ }).click(),
  ])
  await expect(phoneForm.getByText('手機號碼已更新。')).toBeVisible()
  await director.pause(1500)

  // 步驟 6：登出後改以手機號碼雙軌登入
  await director.step(6, '會員', '登出後改以手機號碼雙軌登入')
  await member.gotoProfile()
  await member.clickLogout()
  await expect(page).toHaveURL(/\/login$/)
  await member.fillLoginForm(phone, PASSWORD)
  await director.pause(1200)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
  expect((await member.getProfileData()).email).toBe(email)
  await director.pause(1500)

  await saveScenarioVideo(page, '01-member-lifecycle.webm')
})
