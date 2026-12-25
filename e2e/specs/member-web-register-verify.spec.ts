import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { PASSWORD, newEmail, newPhone, login } from '../support/member-flow'

test('先驗證 Email 再設密碼（含選填手機號碼）全鏈路', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  const phone = newPhone()

  await member.gotoRegister()
  // 先等頁面載入完成再斷言欄位不顯示，避免假綠
  await expect(page.locator('#email')).toBeVisible()
  await expect(page.getByRole('button', { name: '註冊' })).toBeVisible()
  await expect(page.locator('#password')).toBeHidden()
  await expect(page.locator('#confirmPassword')).toBeHidden()
  await expect(page.locator('#displayName')).toBeHidden()

  await page.locator('#email').fill(email)
  await member.submitRegister()

  // 送出後不應洩漏帳號狀態（不可出現 Pending）
  await expect(page.getByText(/已寄出驗證信|請前往信箱/)).toBeVisible()
  await expect(page.getByText('會員狀態：Pending')).toBeHidden()

  const token = await mailpit.waitForToken(email, '請驗證您的會員信箱')
  await member.gotoVerifyEmail(token)

  // 驗證信連結頁應顯示設定密碼、暱稱與選填手機號碼欄位
  await expect(page.locator('#displayName')).toBeVisible()
  await expect(page.locator('#password')).toBeVisible()
  await expect(page.locator('#confirmPassword')).toBeVisible()
  await expect(page.locator('#phoneNumber')).toBeVisible()

  await page.locator('#displayName').fill('先驗證會員')
  await page.locator('#password').fill(PASSWORD)
  await page.locator('#confirmPassword').fill(PASSWORD)
  await page.locator('#phoneNumber').fill(phone)
  await page.getByRole('button', { name: /完成註冊|設定密碼/ }).click()

  await expect(page.getByText('會員狀態：Active')).toBeVisible()

  await login(member, email)
  expect(await member.getProfileData()).toMatchObject({
    email,
    displayName: '先驗證會員',
    status: 'Active',
  })
})

test('設定密碼步驟填寫錯誤格式手機號碼時顯示驗證錯誤', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()

  await member.gotoRegister()
  await expect(page.locator('#email')).toBeVisible()
  await page.locator('#email').fill(email)
  await member.submitRegister()
  await expect(page.getByText(/已寄出驗證信|請前往信箱/)).toBeVisible()

  const token = await mailpit.waitForToken(email, '請驗證您的會員信箱')
  await member.gotoVerifyEmail(token)

  await expect(page.locator('#phoneNumber')).toBeVisible()
  await page.locator('#displayName').fill('格式錯誤會員')
  await page.locator('#password').fill(PASSWORD)
  await page.locator('#confirmPassword').fill(PASSWORD)
  await page.locator('#phoneNumber').fill('12345')
  await page.getByRole('button', { name: /完成註冊|設定密碼/ }).click()

  await expect(page.getByText(/手機號碼|格式/)).toBeVisible()
})

test('登入失敗訊息一律加註「剛註冊請先收驗證信」', async ({ page }) => {
  const member = new MemberPage(page)
  await member.gotoLogin()
  await expect(page.locator('#email')).toBeVisible()
  await member.fillLoginForm(newEmail(), 'Wrong-Passw0rd!')
  await Promise.all([
    page.waitForResponse('**/api/v1/auth/login'),
    member.submitLogin(),
  ])

  await expect(page.getByText(/剛註冊請先收驗證信/)).toBeVisible()
})
