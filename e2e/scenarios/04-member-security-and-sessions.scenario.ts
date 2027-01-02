import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { backdatePasswordChangedAt, clearEmailOtpCooldown } from '../support/db-helper'
import { MAILPIT_URL } from '../support/mailpit-client'
import { poll } from '../support/poll'
import { PASSWORD, login, newEmail, registerAndActivate } from '../support/member-flow'
import { Director, saveScenarioVideo } from './director'

const MEMBER_BASE = 'http://member.1111.com.tw:8080'
const RESET_PASSWORD = 'Passw0rd!Reset#2'
const EXPIRED_NEW_PASSWORD = 'Passw0rd!Final#3'

async function waitForLatestEmailOtpCode(to: string, beforeIds: Set<string>): Promise<string> {
  return poll(async () => {
    const res = await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${to}`)}`)
    const { messages } = (await res.json()) as { messages?: { ID: string }[] }
    for (const summary of messages ?? []) {
      if (beforeIds.has(summary.ID)) continue
      const msg = (await (await fetch(`${MAILPIT_URL}/message/${summary.ID}`)).json()) as { Text?: string; HTML?: string }
      const match = /驗證碼為[：:]\s*(\d{6})/.exec(msg.Text || msg.HTML || '')?.[1]
      if (match) return match
    }
    return undefined
  }, `${to} 新的 6 碼驗證碼信件`)
}

async function listMailIds(to: string): Promise<Set<string>> {
  const res = await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${to}`)}`)
  const { messages } = (await res.json()) as { messages?: { ID: string }[] }
  return new Set((messages ?? []).map((m) => m.ID))
}

test('S4：會員帳號安全（2FA、裝置會話、密碼重設與到期）', async ({ page, browser, mailpit }) => {
  const director = new Director(page, 'S4', 5, '會員')
  await director.init()

  const member = new MemberPage(page)
  const email = newEmail()

  // 鏡頭外前置準備（不錄影）：註冊並啟用會員帳號
  const setupCtx = await browser.newContext()
  try {
    await registerAndActivate(new MemberPage(await setupCtx.newPage()), mailpit, email)
  } finally {
    await setupCtx.close()
  }

  // 步驟 1：登入會員中心啟用第二因子（Email OTP）並檢視一次性復原碼
  await director.step(1, '會員', '登入會員中心啟用第二因子並檢視一次性復原碼')
  await login(member, email)
  await member.gotoTwoFactor()
  await expect(page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()
  await page.locator('#password').fill(PASSWORD)
  await page.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
  const enableCode = await mailpit.waitForCode(email)
  await page.locator('#enableEmailCode').fill(enableCode)
  await page.getByRole('button', { name: '綁定', exact: true }).click()
  const recoverySection = page.locator('section', { hasText: '請立即抄下復原碼' })
  await expect(recoverySection).toBeVisible()
  await director.pause(1500)

  // 步驟 2：登出後重新登入通過第二因子驗證並勾選信任裝置
  await director.step(2, '會員', '登出後重新登入通過第二因子驗證並勾選信任裝置')
  clearEmailOtpCooldown(email)
  const before2faIds = await listMailIds(email)

  await member.gotoProfile()
  await member.clickLogout()
  await expect(page).toHaveURL(/\/login$/)

  await member.fillLoginForm(email, PASSWORD)
  await member.submitLogin()
  await expect(page.locator('#secondFactor')).toBeVisible()
  const loginOtp = await waitForLatestEmailOtpCode(email, before2faIds)
  await page.locator('#secondFactor').fill(loginOtp)
  await page.getByLabel(/信任此裝置 30 天/).check()
  await director.pause(1200)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
  await director.pause(1400)

  // 步驟 3：檢視登入紀錄與裝置會話列表，並單獨撤銷其他裝置
  await director.step(3, '會員', '檢視登入紀錄與裝置會話列表並撤銷其他裝置')
  const bgCtx = await browser.newContext()
  const bgPage = await bgCtx.newPage()
  const bgMember = new MemberPage(bgPage)

  try {
    // 透過不錄影背景 context 以 Email OTP 建立第二台裝置會話
    clearEmailOtpCooldown(email)
    const beforeBgIds = await listMailIds(email)
    await bgMember.gotoLogin()
    await bgMember.fillLoginForm(email, PASSWORD)
    await bgMember.submitLogin()
    await expect(bgPage.locator('#secondFactor')).toBeVisible()
    const bgOtp = await waitForLatestEmailOtpCode(email, beforeBgIds)
    await bgPage.locator('#secondFactor').fill(bgOtp)
    await bgMember.submitLogin()
    await expect(bgPage).toHaveURL(/\/member$/)

    await member.gotoLoginHistory()
    await expect(page.getByRole('heading', { name: '登入紀錄' })).toBeVisible()
    await expect(page.locator('ul > li').first()).toContainText('登入成功')
    await director.pause(1300)

    await member.gotoDevices()
    await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
    await expect(page.locator('ul > li')).toHaveCount(2)
    await director.pause(1200)

    await page.getByRole('button', { name: '登出此裝置' }).first().click()
    await page.getByRole('alertdialog').getByRole('button', { name: '確定登出' }).click()
    await expect(page.locator('ul > li')).toHaveCount(1)
    await expect(page.locator('ul > li')).toContainText('目前這台')
    await director.pause(1400)

    // 步驟 4：執行忘記密碼並開啟 Mailpit 完成重設（背景 context 驗證 Security Stamp 秒級踢出舊會話回傳 401）
    await director.step(4, '會員', '執行忘記密碼重設並驗證 Security Stamp 秒級踢出舊會話')
    // 先讓背景裝置重新登入作為待踢出之舊會話
    clearEmailOtpCooldown(email)
    const beforeBg2Ids = await listMailIds(email)
    await bgMember.gotoLogin()
    await bgMember.fillLoginForm(email, PASSWORD)
    await bgMember.submitLogin()
    await expect(bgPage.locator('#secondFactor')).toBeVisible()
    const bgOtp2 = await waitForLatestEmailOtpCode(email, beforeBg2Ids)
    await bgPage.locator('#secondFactor').fill(bgOtp2)
    await bgMember.submitLogin()
    await expect(bgPage).toHaveURL(/\/member$/)
    expect((await bgMember.api('GET', '/api/v1/member/profile')).status).toBe(200)

    await member.gotoProfile()
    await member.clickLogout()
    await expect(page).toHaveURL(/\/login$/)
    await page.getByRole('link', { name: '忘記密碼？' }).click()
    await expect(page).toHaveURL(/\/forgot-password$/)
    await page.locator('#email').fill(email)
    await director.pause(1100)
    await page.getByRole('button', { name: '寄送重設密碼信件' }).click()
    await expect(page.getByText(/系統將寄出重設密碼說明信件/)).toBeVisible()

    const resetToken = await mailpit.waitForToken(email, '重設您的密碼')
    await page.goto(`${MEMBER_BASE}/reset-password?token=${encodeURIComponent(resetToken)}`)
    await expect(page.getByRole('heading', { name: '重設密碼' })).toBeVisible()
    await page.locator('#newPassword').fill(RESET_PASSWORD)
    await page.locator('#confirmPassword').fill(RESET_PASSWORD)
    await director.pause(1100)
    await page.getByRole('button', { name: '重設密碼' }).click()
    await expect(page.getByRole('link', { name: '前往登入' })).toBeVisible()

    // 背景不錄影 context 驗證舊會話已因 Security Stamp 變更秒級回傳 401
    const kickedRes = await bgMember.api('GET', '/api/v1/member/profile')
    expect(kickedRes.status).toBe(401)
    await director.step(4, '會員', `忘記密碼重設完成，背景舊會話驗證回傳 HTTP ${kickedRes.status}（Security Stamp 踢出）`)
    await director.pause(1600)
  } finally {
    await bgCtx.close()
  }

  // 步驟 5：調整密碼為到期狀態後重新登入，展示密碼到期強制變更並完成更新
  await director.step(5, '會員', '密碼到期強制變更（password-expired）並完成更新')
  backdatePasswordChangedAt(email, 181)
  clearEmailOtpCooldown(email)
  const beforeExpiredIds = await listMailIds(email)
  await member.gotoLogin()
  await member.fillLoginForm(email, RESET_PASSWORD)
  await member.submitLogin()

  // 重設密碼後安全戳記已更新，須再次通過第二因子驗證後進入 password-expired
  await expect(page.locator('#secondFactor')).toBeVisible()
  const expiredOtp = await waitForLatestEmailOtpCode(email, beforeExpiredIds)
  await page.locator('#secondFactor').fill(expiredOtp)
  await member.submitLogin()

  await expect(page).toHaveURL(/\/password-expired$/)
  await expect(page.getByRole('heading', { name: '密碼已到期' })).toBeVisible()
  await page.locator('#expired-new').fill(EXPIRED_NEW_PASSWORD)
  await page.locator('#expired-confirm').fill(EXPIRED_NEW_PASSWORD)
  await director.pause(1200)
  await page.getByRole('button', { name: '變更密碼並登入' }).click()
  await expect(page).toHaveURL(/\/member$/)
  expect((await member.getProfileData()).email).toBe(email)
  await director.pause(1500)

  await saveScenarioVideo(page, '04-member-security-and-sessions.webm')
})
