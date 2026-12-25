import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import type { MailpitClient } from '../support/mailpit-client'

import { PASSWORD, newEmail, newPhone, registerAndActivate, login } from '../support/member-flow'

test('Email 註冊 ➔ 啟用 ➔ 登入全鏈路', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  expect(await member.getProfileData()).toMatchObject({ email, displayName: 'E2E 測試員', status: 'Active' })
  const cookies = await page.context().cookies()
  expect(cookies.some((c) => c.domain.endsWith('.1111.com.tw'))).toBe(true)
})

test('手機 OTP 驗證與手機號碼登入', async ({ page, mailpit, smspit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  const phone = newPhone()
  await member.gotoLogin() // 取得同源以便呼叫 API
  // 註冊表單無手機欄位，改以兩步 API 帶 PhoneNumber 註冊
  const reg = await member.api('POST', '/api/v1/auth/register', { email })
  expect(reg.status).toBe(200)
  const token = await mailpit.waitForToken(email, '請驗證您的會員信箱')
  const complete = await member.api('POST', '/api/v1/auth/register/complete', {
    verificationToken: token,
    password: PASSWORD,
    confirmPassword: PASSWORD,
    displayName: 'E2E 測試員',
    phoneNumber: phone,
  })
  expect(complete.status).toBe(201)

  // verify-phone 只校驗驗證碼、不寫入手機（驗證碼用過即失效，故另用一支號碼）
  const otherPhone = newPhone()
  expect((await member.api('POST', '/api/v1/auth/send-sms-otp', { phoneNumber: otherPhone })).status).toBe(200)
  const otherOtp = await smspit.waitForOtp(otherPhone)
  expect((await member.api('POST', '/api/v1/auth/verify-phone', { phoneNumber: otherPhone, code: otherOtp })).status).toBe(200)

  // 手機須經簡訊驗證綁定後才能登入：先以 Email 登入、綁定，再登出改用手機登入
  await login(member, email)
  expect((await member.api('POST', '/api/v1/auth/send-sms-otp', { phoneNumber: phone })).status).toBe(200)
  const otp = await smspit.waitForOtp(phone)
  expect(otp).toMatch(/^\d{6}$/)
  expect((await member.api('PUT', '/api/v1/member/phone', { phoneNumber: phone, code: otp, currentPassword: PASSWORD })).status).toBe(200)
  await member.clickLogout()
  await expect(page).toHaveURL(/\/login$/)

  await login(member, phone)
  expect((await member.getProfileData()).email).toBe(email)
})

test('個人檔案生日 Write-Once', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  const first = await member.api('PATCH', '/api/v1/member/profile', { birthday: '1995-05-20' })
  expect(first.status).toBe(200)
  const second = await member.api('PATCH', '/api/v1/member/profile', { birthday: '1990-01-01' })
  expect(second.status).toBe(409)
})

test('登出後 Auth Guard 攔截受保護路由', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await member.clickLogout()
  await expect(page).toHaveURL(/\/login$/)
  await member.gotoProfile()
  await expect(page).toHaveURL(/\/login\?returnUrl=\/member$/)
})

test('連續輸錯密碼第 4 次起倒數，送出鈕停用，時間到恢復', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await member.gotoLogin()
  await member.fillLoginForm(email, 'Wrong-Passw0rd!')
  const button = page.getByRole('button', { name: '登入' })
  const countdown = page.getByText(/請於 .*後再試/)

  for (let i = 0; i < 3; i++) {
    await Promise.all([page.waitForResponse('**/api/v1/auth/login'), member.submitLogin()])
    await expect(button).toBeEnabled()
    await expect(countdown).toBeHidden()
  }
  await member.submitLogin()
  await expect(countdown).toBeVisible()
  await expect(button).toBeDisabled()

  await expect(button).toBeEnabled({ timeout: 10_000 })
  await expect(countdown).toBeHidden()
  await member.fillLoginForm(email, PASSWORD)
  await member.submitLogin()
  await page.waitForURL('**/member')
})
