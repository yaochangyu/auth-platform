import { test, expect } from '../support/test-fixtures'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { DemoHubPage } from '../pages/demo-hub-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { clearEmailOtpCooldown, promoteToAdmin } from '../support/db-helper'
import { PASSWORD, enableEmailOtp, newEmail, registerAndActivate } from '../support/member-flow'
import { Director, saveScenarioVideo } from './director'

const ADMIN_BASE = 'http://admin.1111.com.tw:8093'
const DEV_BASE = 'http://developer.1111.com.tw:8092'

test('S5：管理員治理、緊急斷路、會員停權與稽核日誌', async ({ page, browser, mailpit }) => {
  const director = new Director(page, 'S5', 10, '開發者')
  await director.init()

  const devEmail = newEmail()
  const adminEmail = newEmail()
  const superEmail = newEmail()
  const candidateEmail = newEmail()
  const appName = `治理斷路示範-${Date.now().toString().slice(-4)}`
  const siteSlug = `gov-${Date.now().toString().slice(-6)}`

  // 鏡頭外前置準備：建立開發者、一般管理員、超級管理員（含 Email OTP）與待指派會員
  const setupCtx = await browser.newContext()
  const setupPage = await setupCtx.newPage()
  try {
    const setupMember = new MemberPage(setupPage)
    await registerAndActivate(setupMember, mailpit, superEmail)
    promoteToAdmin(superEmail, 'super_admin')
    await setupMember.gotoLogin()
    await setupMember.fillLoginForm(superEmail, PASSWORD)
    await setupMember.submitLogin()
    await expect(setupPage).toHaveURL(/\/member$/)
    await enableEmailOtp(setupMember, mailpit, superEmail)
    await setupMember.clickLogout()

    await registerAndActivate(setupMember, mailpit, adminEmail)
    promoteToAdmin(adminEmail, 'admin')

    await registerAndActivate(setupMember, mailpit, devEmail)
    await registerAndActivate(setupMember, mailpit, candidateEmail)
  } finally {
    await setupCtx.close()
  }

  const member = new MemberPage(page)
  const dev = new DeveloperPage(page)
  const admin = new AdminPage(page)
  const demoHub = new DemoHubPage(page)
  const consent = new AuthorizeConsentPage(page)

  // 步驟 1：開發者登入並建立應用專案送審
  await director.step(1, '開發者', '登入開發者後台並建立應用專案送審')
  await member.gotoLogin()
  await member.fillLoginForm(devEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)

  await dev.gotoNewApp()
  await dev.fillAppForm({ name: appName, description: '示範退件、緊急斷路與會員停權流程', contactEmail: devEmail })
  await director.pause(1000)
  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  const appId = page.url().split('/').pop()!
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()
  await director.pause(1200)

  // 步驟 2：管理員退件並填寫原因（Rejected）
  await director.switchRole('管理員', '切換為管理員審查申請')
  await director.step(2, '管理員', '退件應用專案申請並填寫退件原因')
  await admin.gotoAppDetail(appId)
  await expect(page).toHaveURL(/\/login/)
  await member.fillLoginForm(adminEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/applications/${appId}`))
  await admin.rejectApp('請補充更具體的應用用途與資料使用說明')
  await expect(page.getByText('已退件', { exact: true })).toBeVisible()
  await director.pause(1400)

  // 步驟 3：開發者修正內容後重新送審（resubmit）
  await director.switchRole('開發者', '切換回開發者修正並重送申請')
  await director.step(3, '開發者', '依退件原因補充用途說明並重新送審')
  await dev.gotoAppDetail(appId)
  await member.fillLoginForm(devEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${DEV_BASE}/apps/${appId}`))
  await dev.resubmitApp('已補充完整業務用途與會員個資最小化聲明')
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()
  await director.pause(1200)

  // 步驟 4：管理員核准上線（Active）
  await director.switchRole('管理員', '切換為管理員核准應用上架')
  await director.step(4, '管理員', '核准應用專案上線（Active）')
  await admin.gotoAppDetail(appId)
  await member.fillLoginForm(adminEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/applications/${appId}`))
  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
  await director.pause(1300)

  // 步驟 5：開發者設定 OAuth Client 並於 DemoHub 完成串接與授權登入
  await director.switchRole('開發者', '設定 OAuth Client 並發行 Secret')
  await director.step(5, '開發者', '設定 DemoHub 回呼網址並發行 Client Secret')
  await dev.gotoOAuth(appId)
  await member.fillLoginForm(devEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${DEV_BASE}/apps/${appId}/oauth`))
  await dev.fillOAuthForm({
    redirectUri: `${demoHub.baseUrl}/sites/${siteSlug}/callback`,
    clientType: 'Confidential',
    scopes: ['openid', 'profile', 'email', 'offline_access'],
  })
  await dev.submitOAuthForm()
  const clientId = await dev.getClientId()
  await dev.issueSecret()
  const clientSecret = await dev.getIssuedSecretText()
  await director.pause(1200)
  await dev.dismissSecret()

  await director.switchRole('會員', '於 DemoHub 串接站台並以會員完成授權登入')
  await demoHub.gotoHub()
  await page.getByRole('button', { name: '新增站台' }).click()
  const modal = page.locator('form', { hasText: '站台代碼' })
  await expect(modal).toBeVisible()
  await modal.getByRole('button', { name: '手動貼入 Client ID / Secret' }).click()
  await modal.getByPlaceholder('例如 shop-c').fill(siteSlug)
  await modal.getByPlaceholder('例如 C 線上書店').fill(appName)
  await modal.locator('input.font-mono[type="text"]').last().fill(clientId)
  await modal.locator('input[type="password"]').fill(clientSecret)
  await modal.getByRole('button', { name: '建立站台' }).click()
  await expect(modal).toBeHidden()

  await demoHub.gotoSite(siteSlug)
  await demoHub.clickSsoLogin()
  await consent.login(candidateEmail, PASSWORD)
  await expect(consent.approveButton()).toBeVisible()
  await consent.approve()
  await expect(page.getByText('已透過 Auth Platform SSO 登入')).toBeVisible()
  await director.pause(1400)

  // 步驟 6：管理員觸發一鍵緊急斷路（應用停用）並於 DemoHub 驗證立即失效
  const demoCookies = (await page.context().cookies()).filter((c) => c.domain === '127.0.0.1')
  await director.switchRole('管理員', '切換為管理員執行緊急斷路')
  if (demoCookies.length) await page.context().addCookies(demoCookies)
  await director.step(6, '管理員', '對應用專案觸發一鍵緊急斷路（停用）')
  await admin.gotoAppDetail(appId)
  await member.fillLoginForm(adminEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/applications/${appId}`))
  await admin.suspendApp('偵測異常請求，立即啟動緊急斷路')
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await director.pause(1400)

  await director.step(7, '會員', '切回 DemoHub 驗證既有授權與新登入立即失效')
  await demoHub.gotoSite(siteSlug)
  await page.getByRole('button', { name: '重新呼叫 /connect/userinfo' }).click()
  await expect(page.locator('[role="alert"], .text-\\[var\\(--danger\\)\\]').first()).toBeVisible()
  await director.pause(1200)

  await page.getByRole('button', { name: '登出本站（不影響其他站）' }).click()
  await expect(page.getByRole('button', { name: '使用 Auth Platform SSO 登入' })).toBeVisible()
  await demoHub.clickSsoLogin()
  await expect(page.getByText(/error:|invalid_|停用|拒絕|無法/i).first()).toBeVisible()
  await director.pause(1500)

  // 步驟 8：管理員取消應用停用後，對開發者執行會員停權（連帶停用應用）與復權（應用不自動復原）
  await director.switchRole('管理員', '示範會員停權連帶停用與復權行為')
  await director.step(8, '管理員', '會員停權連帶停用啟用中應用，復權後應用不自動復原')
  await admin.gotoAppDetail(appId)
  await member.fillLoginForm(adminEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/applications/${appId}`))
  await admin.clickUnsuspend()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  await admin.gotoMembers()
  await admin.searchMember(devEmail)
  const devRow = admin.memberRow(devEmail)
  await expect(devRow).toBeVisible()
  await admin.suspendMember(devRow, '會員違規處分：連帶緊急斷路', PASSWORD)
  await expect(page.getByRole('status')).toContainText(appName)
  await expect(devRow).toContainText('・停權')
  await director.pause(1400)

  await admin.reinstateMember(devRow, PASSWORD, '確認完成改善後復權')
  await expect(devRow).toContainText('啟用中')
  await admin.gotoAppDetail(appId)
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await director.pause(1400)

  // 步驟 9：查閱不可篡改稽核日誌（涵蓋退件、核准、斷路與會員停權軌跡）
  await director.step(9, '管理員', '查閱不可篡改稽核日誌軌跡')
  await admin.gotoAuditLogs()
  await expect(page.getByRole('heading', { name: '稽核紀錄' })).toBeVisible()
  await expect(page.locator('main ul > li').first()).toBeVisible()
  const auditListText = await page.locator('main ul').innerText()
  for (const action of ['application.reject', 'application.approve', 'application.suspend', 'member.disable']) {
    expect(auditListText, `稽核日誌應包含 ${action}`).toContain(action)
  }
  await director.pause(1600)

  // 步驟 10：超級管理員示範指派與撤銷平台管理員
  await director.switchRole('超級管理員', '切換為超級管理員示範指派與撤銷管理員')
  await director.step(10, '超級管理員', '指派與撤銷平台管理員權限')
  clearEmailOtpCooldown(superEmail)
  await mailpit.clearMessages()
  await admin.gotoAdministrators()
  await member.fillLoginForm(superEmail, PASSWORD)
  await member.submitLogin()
  const code = await mailpit.waitForCode(superEmail)
  await page.locator('#secondFactor').fill(code)
  await page.getByRole('button', { name: '登入' }).click()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/administrators`))

  await page.locator('#email').fill(candidateEmail)
  await page.getByRole('button', { name: '搜尋' }).click()
  const candidateItem = page.locator('section', { hasText: '指派管理員' }).locator('ul > li', { hasText: candidateEmail })
  await candidateItem.getByRole('button', { name: '指派' }).click()
  await admin.confirmPasswordDialog(PASSWORD, '指派')
  const assignedRow = admin.administratorRow(candidateEmail)
  await expect(admin.roleBadge(assignedRow, '管理員')).toBeVisible()
  await director.pause(1300)

  await assignedRow.getByRole('button', { name: '撤銷' }).click()
  await admin.confirmPasswordDialog(PASSWORD, '撤銷')
  await expect(admin.administratorRow(candidateEmail)).toHaveCount(0)
  await director.pause(1500)

  await saveScenarioVideo(page, '05-admin-governance-circuit-breaker.webm')
})
