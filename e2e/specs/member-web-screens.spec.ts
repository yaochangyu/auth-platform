import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { MAILPIT_URL } from '../support/mailpit-client'
import { poll } from '../support/poll'
import { PASSWORD, newEmail, newPhone, registerAndActivate, login } from '../support/member-flow'

async function waitForMailSubject(to: string, subjectKeyword: string) {
  return poll(async () => {
    const res = await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${to}`)}`)
    const { messages } = (await res.json()) as { messages?: { Subject: string }[] }
    return messages?.find((m) => m.Subject.includes(subjectKeyword))?.Subject
  }, `${to} 主旨含「${subjectKeyword}」的信件`)
}

async function enableEmailOtpViaUi(member: MemberPage, mailpit: { waitForCode: (to: string, subject?: string) => Promise<string> }, email: string) {
  await member.gotoTwoFactor()
  await expect(member.page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()
  await member.page.locator('#password').fill(PASSWORD)
  await member.page.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
  const code = await mailpit.waitForCode(email)
  await member.page.locator('#enableEmailCode').fill(code)
  await member.page.getByRole('button', { name: '綁定', exact: true }).click()
  const recoverySection = member.page.locator('section', { hasText: '請立即抄下復原碼' })
  await expect(recoverySection).toBeVisible()
  const codes = await recoverySection.locator('ul li').allInnerTexts()
  expect(codes.length).toBeGreaterThanOrEqual(8)
  return codes
}

test.describe('AC1: 裝置頁登出所有裝置', () => {
  test('輸入正確密碼執行登出所有裝置，僅保留目前裝置、其他裝置登出並寄送通知信', async ({ page, browser, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const otherContext = await browser.newContext()
    const otherPage = await otherContext.newPage()
    const otherMember = new MemberPage(otherPage)
    await login(otherMember, email)

    try {
      await member.gotoDevices()
      await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
      await expect(page.locator('ul > li')).toHaveCount(2)

      await page.getByRole('button', { name: /登出所有裝置/ }).click()
      const dialog = page.getByRole('alertdialog').or(page.getByRole('dialog')).or(page.locator('form', { hasText: '登出所有裝置' }))
      await dialog.getByLabel(/目前密碼|密碼/).fill(PASSWORD)
      await dialog.getByRole('button', { name: /確定登出|登出所有裝置|確認/ }).click()

      await expect(page.locator('ul > li')).toHaveCount(1)
      await expect(page.locator('ul > li')).toContainText('目前這台')

      // 目前這台仍維持登入狀態
      await page.reload()
      await expect(page).toHaveURL(/\/devices$/)
      await expect(page.locator('ul > li')).toHaveCount(1)

      // 其他裝置的 Session 已被撤銷
      await otherMember.gotoProfile()
      await expect(otherPage).toHaveURL(/\/login/)

      // 寄出登出所有裝置通知信
      const subject = await waitForMailSubject(email, '登出')
      expect(subject).toBeTruthy()
    } finally {
      await otherContext.close()
    }
  })

  test('登出所有裝置輸入錯誤密碼時顯示錯誤，不影響其他裝置的登入狀態', async ({ page, browser, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const otherContext = await browser.newContext()
    const otherPage = await otherContext.newPage()
    const otherMember = new MemberPage(otherPage)
    await login(otherMember, email)

    try {
      await member.gotoDevices()
      await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
      await expect(page.locator('ul > li')).toHaveCount(2)

      await page.getByRole('button', { name: /登出所有裝置/ }).click()
      const dialog = page.getByRole('alertdialog').or(page.getByRole('dialog')).or(page.locator('form', { hasText: '登出所有裝置' }))
      await dialog.getByLabel(/目前密碼|密碼/).fill('Wrong-Passw0rd!')
      await dialog.getByRole('button', { name: /確定登出|登出所有裝置|確認/ }).click()

      await expect(page.getByRole('alert')).toBeVisible()
      await expect(page.locator('ul > li')).toHaveCount(2)

      await otherMember.gotoProfile()
      await expect(otherPage).toHaveURL(/\/member$/)
    } finally {
      await otherContext.close()
    }
  })
})

test.describe('AC2: 變更手機號碼（含驗證碼流程）', () => {
  test('可綁定並變更手機號碼，完成後可用新手機登入且舊手機無法登入', async ({ page, mailpit, smspit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    const phone1 = newPhone()
    const phone2 = newPhone()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await member.gotoAccountEdit()
    await expect(page.getByRole('heading', { name: '編輯會員資料' })).toBeVisible()

    const phoneForm = page.locator('form', { hasText: /手機號碼/ })
    await expect(phoneForm).toBeVisible()
    await phoneForm.getByLabel(/新手機號碼|手機號碼/).fill(phone1)
    await phoneForm.getByRole('button', { name: /寄出.*驗證碼|寄送驗證碼|發送驗證碼/ }).click()

    const otp1 = await smspit.waitForOtp(phone1)
    await phoneForm.getByLabel(/簡訊驗證碼|驗證碼/).fill(otp1)
    await phoneForm.getByLabel(/目前密碼/).fill(PASSWORD)
    await phoneForm.getByRole('button', { name: /變更手機|綁定手機|確認變更|儲存/ }).click()

    await expect(phoneForm.getByText(/已更新|已綁定|成功/)).toBeVisible()

    // 登出改用 phone1 登入
    await member.gotoProfile()
    await member.clickLogout()
    await expect(page).toHaveURL(/\/login$/)
    await login(member, phone1)
    expect((await member.getProfileData()).email).toBe(email)

    // 變更為 phone2
    await member.gotoAccountEdit()
    await expect(phoneForm).toContainText(phone1)
    await phoneForm.getByLabel(/新手機號碼|手機號碼/).fill(phone2)
    await phoneForm.getByRole('button', { name: /寄出.*驗證碼|寄送驗證碼|發送驗證碼/ }).click()

    const otp2 = await smspit.waitForOtp(phone2)
    await phoneForm.getByLabel(/簡訊驗證碼|驗證碼/).fill(otp2)
    await phoneForm.getByLabel(/目前密碼/).fill(PASSWORD)
    await phoneForm.getByRole('button', { name: /變更手機|綁定手機|確認變更|儲存/ }).click()

    await expect(phoneForm.getByText(/已更新|成功/)).toBeVisible()

    // 登出改用 phone2 登入成功，舊手機 phone1 失敗
    await member.gotoProfile()
    await member.clickLogout()
    await expect(page).toHaveURL(/\/login$/)
    await member.fillLoginForm(phone1, PASSWORD)
    await Promise.all([page.waitForResponse('**/api/v1/auth/login'), member.submitLogin()])
    await expect(page).toHaveURL(/\/login$/)

    await login(member, phone2)
    expect((await member.getProfileData()).email).toBe(email)
  })

  test('輸入錯誤簡訊驗證碼或錯誤目前密碼時顯示錯誤且不更新手機', async ({ page, mailpit, smspit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    const phone = newPhone()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await member.gotoAccountEdit()
    const phoneForm = page.locator('form', { hasText: /手機號碼/ })
    await expect(phoneForm).toBeVisible()

    await phoneForm.getByLabel(/新手機號碼|手機號碼/).fill(phone)
    await phoneForm.getByRole('button', { name: /寄出.*驗證碼|寄送驗證碼|發送驗證碼/ }).click()
    const otp = await smspit.waitForOtp(phone)

    // 錯誤簡訊驗證碼
    await phoneForm.getByLabel(/簡訊驗證碼|驗證碼/).fill('000000')
    await phoneForm.getByLabel(/目前密碼/).fill(PASSWORD)
    await phoneForm.getByRole('button', { name: /變更手機|綁定手機|確認變更|儲存/ }).click()
    await expect(phoneForm.getByRole('alert')).toBeVisible()

    // 錯誤目前密碼
    await phoneForm.getByLabel(/簡訊驗證碼|驗證碼/).fill(otp)
    await phoneForm.getByLabel(/目前密碼/).fill('Wrong-Passw0rd!')
    await phoneForm.getByRole('button', { name: /變更手機|綁定手機|確認變更|儲存/ }).click()
    await expect(phoneForm.getByRole('alert')).toBeVisible()

    // 確認手機未綁定成功
    await member.gotoProfile()
    await member.clickLogout()
    await member.fillLoginForm(phone, PASSWORD)
    await Promise.all([page.waitForResponse('**/api/v1/auth/login'), member.submitLogin()])
    await expect(page).toHaveURL(/\/login$/)
  })

  test('變更為已被其他會員綁定的手機號碼時顯示錯誤', async ({ page, mailpit, smspit }) => {
    const memberA = new MemberPage(page)
    const emailA = newEmail()
    const sharedPhone = newPhone()
    await registerAndActivate(memberA, mailpit, emailA)
    await login(memberA, emailA)
    expect((await memberA.api('POST', '/api/v1/auth/send-sms-otp', { phoneNumber: sharedPhone })).status).toBe(200)
    const otpA = await smspit.waitForOtp(sharedPhone)
    expect((await memberA.api('PUT', '/api/v1/member/phone', { phoneNumber: sharedPhone, code: otpA, currentPassword: PASSWORD })).status).toBe(200)
    await memberA.clickLogout()

    const memberB = new MemberPage(page)
    const emailB = newEmail()
    await registerAndActivate(memberB, mailpit, emailB)
    await login(memberB, emailB)

    await memberB.gotoAccountEdit()
    const phoneForm = page.locator('form', { hasText: /手機號碼/ })
    await expect(phoneForm).toBeVisible()

    await phoneForm.getByLabel(/新手機號碼|手機號碼/).fill(sharedPhone)
    await phoneForm.getByRole('button', { name: /寄出.*驗證碼|寄送驗證碼|發送驗證碼/ }).click()
    const otpB = await smspit.waitForOtp(sharedPhone)

    await phoneForm.getByLabel(/簡訊驗證碼|驗證碼/).fill(otpB)
    await phoneForm.getByLabel(/目前密碼/).fill(PASSWORD)
    await phoneForm.getByRole('button', { name: /變更手機|綁定手機|確認變更|儲存/ }).click()

    await expect(phoneForm.getByRole('alert')).toBeVisible()
  })
})

test.describe('AC3: 二階段驗證頁使用復原碼', () => {
  test('可用復原碼重新產生復原碼，新復原碼顯示且舊復原碼失效', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const initialCodes = await enableEmailOtpViaUi(member, mailpit, email)

    await page.getByLabel('復原碼').check()
    await page.locator('#password').fill(PASSWORD)
    await page.getByPlaceholder(/復原碼/).fill(initialCodes[0])
    await page.getByRole('button', { name: '重新產生復原碼' }).click()

    const recoverySection = page.locator('section', { hasText: '請立即抄下復原碼' })
    await expect(recoverySection).toBeVisible()
    const newCodes = await recoverySection.locator('ul li').allInnerTexts()
    expect(newCodes.length).toBe(initialCodes.length)
    expect(newCodes).not.toEqual(initialCodes)
    await expect(page.getByText(/尚有 10 組可用的復原碼/)).toBeVisible()

    // 舊復原碼應已作廢
    await page.getByPlaceholder(/復原碼/).fill(initialCodes[1])
    await page.getByRole('button', { name: '重新產生復原碼' }).click()
    await expect(page.getByRole('alert')).toBeVisible()
  })

  test('可用復原碼關閉二階段驗證，關閉後可用密碼直接登入', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const initialCodes = await enableEmailOtpViaUi(member, mailpit, email)

    await page.getByLabel('復原碼').check()
    await page.locator('#password').fill(PASSWORD)
    await page.getByPlaceholder(/復原碼/).fill(initialCodes[0])
    await page.getByRole('button', { name: '解除 Email 驗證碼' }).click()

    await expect(page.getByRole('button', { name: '寄出驗證碼到我的信箱' })).toBeVisible()
    await expect(page.getByText(/已啟用（/)).toBeHidden()

    await member.gotoProfile()
    await member.clickLogout()
    await expect(page).toHaveURL(/\/login$/)
    await login(member, email)
    expect((await member.getProfileData()).email).toBe(email)
  })

  test('使用無效復原碼或錯誤密碼時顯示錯誤，不關閉 2FA 也不消耗復原碼', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const initialCodes = await enableEmailOtpViaUi(member, mailpit, email)

    // 無效復原碼
    await page.getByLabel('復原碼').check()
    await page.locator('#password').fill(PASSWORD)
    await page.getByPlaceholder(/復原碼/).fill('INVALID-CODE')
    await page.getByRole('button', { name: '解除 Email 驗證碼' }).click()
    await expect(page.getByRole('alert')).toBeVisible()
    await expect(page.getByText(/尚有 10 組可用的復原碼/)).toBeVisible()

    // 錯誤密碼（不應消耗復原碼）
    await page.locator('#password').fill('Wrong-Passw0rd!')
    await page.getByPlaceholder(/復原碼/).fill(initialCodes[0])
    await page.getByRole('button', { name: '解除 Email 驗證碼' }).click()
    await expect(page.getByRole('alert')).toBeVisible()
    await expect(page.getByText(/尚有 10 組可用的復原碼/)).toBeVisible()
  })
})

test.describe('AC4: 登入紀錄頁顯示登入方式（Story 23）', () => {
  test('每筆紀錄顯示登入方式（含密碼登入、密碼錯誤失敗與二階段驗證登入）', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)

    // 1. 密碼錯誤失敗一次 + 密碼登入成功
    await member.gotoLogin()
    await member.fillLoginForm(email, 'Wrong-Passw0rd!')
    await Promise.all([page.waitForResponse('**/api/v1/auth/login'), member.submitLogin()])
    await login(member, email)

    // 2. 啟用 2FA 後登出，再以二階段驗證登入
    const recoveryCodes = await enableEmailOtpViaUi(member, mailpit, email)
    await member.gotoProfile()
    await member.clickLogout()
    await expect(page).toHaveURL(/\/login$/)

    await member.fillLoginForm(email, PASSWORD)
    await member.submitLogin()
    await page.getByRole('button', { name: '改用復原碼' }).click()
    await page.locator('#secondFactor').fill(recoveryCodes[0])
    await member.submitLogin()
    await page.waitForURL('**/member')

    await member.gotoLoginHistory()
    await expect(page.getByRole('heading', { name: '登入紀錄' })).toBeVisible()
    const items = page.locator('ul > li')
    await expect(items).toHaveCount(3)

    await expect(items.filter({ hasText: '登入失敗' })).toContainText(/登入方式：/)
    await expect(items.filter({ hasText: /登入方式：.*(密碼|password)/i })).toHaveCount(2)
    await expect(items.filter({ hasText: /登入方式：.*(二階段驗證|2FA|two-factor)/i })).toHaveCount(1)
  })
})
