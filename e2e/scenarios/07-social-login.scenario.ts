import { expect, test } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { clearEmailOtpCooldown } from '../support/db-helper'
import { MAILPIT_URL } from '../support/mailpit-client'
import { PASSWORD, enableEmailOtp, login, newEmail, registerAndActivate } from '../support/member-flow'
import { poll } from '../support/poll'
import { Director, saveScenarioVideo } from './director'

const MEMBER_BASE = 'http://member.1111.com.tw:8080'

async function setMockOidcUser(user: { sub: string; email: string; name: string; email_verified?: boolean }) {
  const port = process.env.E2E_MOCK_OIDC_PORT?.trim()
  if (!port) throw new Error('缺少 E2E_MOCK_OIDC_PORT')
  const res = await fetch(`http://127.0.0.1:${port}/__control/user`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(user),
  })
  if (!res.ok) throw new Error(`設定 Mock OIDC 使用者失敗：${res.status}`)
}

async function waitForLoginEmailOtp(to: string, beforeIds: Set<string>): Promise<string> {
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
  }, `${to} 的 6 碼登入驗證碼`)
}

test('S7：社群登入（Mock OIDC）、帳號綁定與 2FA 驗證', async ({ page, browser, mailpit }) => {
  const director = new Director(page, 'S7', 5, '會員')
  await director.init()

  const newSocialEmail = newEmail()
  const existingEmail = newEmail()
  const suffix = Date.now().toString().slice(-6)

  // 鏡頭外前置準備：建立一個已啟用 Email OTP 的既有會員（供示範 link-required、綁定與社群登入 2FA）
  const setupCtx = await browser.newContext()
  const setupPage = await setupCtx.newPage()
  try {
    const setupMember = new MemberPage(setupPage)
    await registerAndActivate(setupMember, mailpit, existingEmail)
    await login(setupMember, existingEmail)
    await enableEmailOtp(setupMember, mailpit, existingEmail)
    await setupMember.clickLogout()
  } finally {
    await setupCtx.close()
  }

  const member = new MemberPage(page)

  // 步驟 1：新會員首次透過 Google（Mock OIDC）授權並自動註冊登入
  await setMockOidcUser({ sub: `mock-new-${suffix}`, email: newSocialEmail, name: '社群新會員' })
  await member.gotoLogin()
  await director.step(1, '會員', '點擊使用 Google 登入並於 Mock OIDC 同意授權')
  await expect(page.getByRole('button', { name: '使用 Google 登入' })).toBeVisible()
  await director.pause(900)
  await page.getByRole('button', { name: '使用 Google 登入' }).click()

  await expect(page.getByText('Mock Google OIDC Provider')).toBeVisible()
  await director.pause(1100)
  await page.getByRole('button', { name: '同意並登入' }).click()

  await expect(page).toHaveURL(/\/member$/)
  await director.pause(1200)

  // 步驟 2：檢視自動建立的 Google 綁定並登出
  await director.step(2, '會員', '檢視已綁定的社群帳號後登出')
  await page.goto(`${MEMBER_BASE}/social-identities`)
  await expect(page.getByRole('heading', { name: '已綁定的社群帳號' })).toBeVisible()
  await expect(page.getByText('Google', { exact: true })).toBeVisible()
  await director.pause(1200)
  await member.clickLogout()

  // 步驟 3：以既有會員 Email 但未驗證（email_verified: false）嘗試直接社群登入 → 觸發 link-required 帳號接管防護
  await setMockOidcUser({ sub: `mock-existing-${suffix}`, email: existingEmail, name: '既有會員', email_verified: false })
  await director.step(3, '會員', '社群端 Email 未驗證時嘗試登入既有帳號，觸發 link-required 防護')
  await page.getByRole('button', { name: '使用 Google 登入' }).click()
  await expect(page.getByText('Mock Google OIDC Provider')).toBeVisible()
  await page.getByRole('button', { name: '同意並登入' }).click()

  await expect(page.getByText(/這個 Email 已有會員帳號/)).toBeVisible()
  await director.pause(1400)

  // 步驟 4：先以密碼＋Email OTP 登入會員中心，再綁定 Google 帳號
  await director.step(4, '會員', '登入會員中心並前往社群帳號管理完成 Google 綁定')
  clearEmailOtpCooldown(existingEmail)
  const beforeBindList = await (await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${existingEmail}`)}`)).json() as { messages?: { ID: string }[] }
  const beforeBindIds = new Set((beforeBindList.messages ?? []).map((m) => m.ID))

  await member.fillLoginForm(existingEmail, PASSWORD)
  await member.submitLogin()
  const bindOtp = await waitForLoginEmailOtp(existingEmail, beforeBindIds)
  await page.locator('#secondFactor').fill(bindOtp)
  await page.getByRole('button', { name: '登入', exact: true }).click()
  await expect(page).toHaveURL(/\/member$/)

  await page.goto(`${MEMBER_BASE}/social-identities`)
  await expect(page.getByRole('button', { name: '綁定 Google' })).toBeVisible()
  await director.pause(900)
  await page.getByRole('button', { name: '綁定 Google' }).click()
  await expect(page.getByText('Mock Google OIDC Provider')).toBeVisible()
  await director.pause(900)
  await page.getByRole('button', { name: '同意並登入' }).click()

  await expect(page.getByText('Google', { exact: true })).toBeVisible()
  await director.pause(1200)
  await member.clickLogout()

  // 步驟 5：已綁定且啟用 Email OTP 的會員以 Google 登入 → 動態顯示可用 2FA 選項並完成驗證
  await director.step(5, '會員', '以已綁定帳號走 Google 登入，通過回呼動態顯示的 2FA 驗證')
  clearEmailOtpCooldown(existingEmail)
  const beforeSocialList = await (await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${existingEmail}`)}`)).json() as { messages?: { ID: string }[] }
  const beforeSocialIds = new Set((beforeSocialList.messages ?? []).map((m) => m.ID))

  await page.getByRole('button', { name: '使用 Google 登入' }).click()
  await expect(page.getByText('Mock Google OIDC Provider')).toBeVisible()
  await page.getByRole('button', { name: '同意並登入' }).click()

  await expect(page).toHaveURL(/social=two-factor/)
  await expect(page.getByText('信箱收到的 6 碼驗證碼')).toBeVisible()
  await expect(page.getByRole('button', { name: '改用 Authenticator' })).toBeHidden()
  await director.pause(1000)

  const socialOtp = await waitForLoginEmailOtp(existingEmail, beforeSocialIds)
  await page.locator('#secondFactor').fill(socialOtp)
  await page.getByRole('button', { name: '登入', exact: true }).click()

  await expect(page).toHaveURL(/\/member$/)
  await director.pause(1400)

  await saveScenarioVideo(page, '07-social-login.webm')
})
