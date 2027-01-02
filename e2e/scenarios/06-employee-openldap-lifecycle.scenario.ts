import { test, expect } from '../support/test-fixtures'
import { AdminPage } from '../pages/admin-page'
import { MemberPage } from '../pages/member-page'
import { clearEmailOtpCooldown, clearEmailVerified, promoteToAdmin, setMemberStatus } from '../support/db-helper'
import { hasPwdEndTimeInLdap } from '../support/ldap-helper'
import { PASSWORD, enableEmailOtp, newEmail, registerAndActivate } from '../support/member-flow'
import { Director, saveScenarioVideo } from './director'

const ADMIN_BASE = 'http://admin.1111.com.tw:8093'
const STAFF_NEW_PASSWORD = 'StaffNew@2026!1'

test('S6：員工帳號（OpenLDAP）全生命週期', async ({ page, browser, mailpit }) => {
  const director = new Director(page, 'S6', 6, '超級管理員')
  await director.init()

  const superEmail = newEmail()
  const adminEmail = newEmail()
  const staffEmail = newEmail()

  // 鏡頭外前置準備：建立超級管理員（含 Email OTP）、一般管理員與佔用公司 Email 的未驗證一般帳號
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

    await registerAndActivate(setupMember, mailpit, staffEmail)
    setMemberStatus(staffEmail, 0)
    clearEmailVerified(staffEmail)
  } finally {
    await setupCtx.close()
  }

  const member = new MemberPage(page)
  const admin = new AdminPage(page)

  // 步驟 1：超級管理員登入管理後台並建立員工帳號（作廢未驗證佔用 Email，取得一次性臨時密碼）
  await director.step(1, '超級管理員', '建立員工帳號（作廢未驗證 Email 並取得臨時密碼）')
  clearEmailOtpCooldown(superEmail)
  await mailpit.clearMessages()
  await admin.gotoMembers()
  await expect(page).toHaveURL(/\/login/)
  await member.fillLoginForm(superEmail, PASSWORD)
  await member.submitLogin()
  const loginCode = await mailpit.waitForCode(superEmail)
  await page.locator('#secondFactor').fill(loginCode)
  await page.getByRole('button', { name: '登入' }).click()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/members`))

  await page.getByRole('button', { name: '建立員工帳號' }).click()
  const createDialog = page.getByRole('dialog')
  await createDialog.getByLabel('員工 Email').fill(staffEmail)
  await createDialog.getByLabel('顯示名稱').fill('陳小華')
  await createDialog.locator('#currentPassword').fill(PASSWORD)
  await createDialog.getByRole('button', { name: '確定建立' }).click()

  const conflictDialog = page.getByRole('alertdialog')
  await expect(conflictDialog).toBeVisible()
  await director.pause(1200)
  await conflictDialog.getByRole('button', { name: /作廢.*建立/ }).click()

  const tempPwdNotice = page.getByTestId('employee-temporary-password')
  await expect(tempPwdNotice).toBeVisible()
  const tempPassword = (await tempPwdNotice.innerText()).trim()
  expect(tempPassword.length).toBeGreaterThan(8)
  await director.pause(1600)

  // 步驟 2：員工以臨時密碼首次登入並強制變更密碼
  await director.switchRole('員工', '切換為員工以臨時密碼首次登入')
  await director.step(2, '員工', '以臨時密碼首次登入並強制變更密碼')
  await member.gotoLogin()
  await member.fillLoginForm(staffEmail, tempPassword)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/password-expired$/)
  await expect(page.getByRole('heading', { name: '請設定新密碼' })).toBeVisible()
  await director.pause(1200)

  await page.getByLabel('目前密碼').fill(tempPassword)
  await page.locator('#expired-new').fill(STAFF_NEW_PASSWORD)
  await page.locator('#expired-confirm').fill(STAFF_NEW_PASSWORD)
  await page.getByRole('button', { name: '變更密碼並登入' }).click()
  await expect(page).toHaveURL(/\/member$/)
  const { id: staffMemberId } = (await member.api('GET', '/api/v1/member/profile')).body as { id: string }
  await director.pause(1400)

  // 步驟 3：展示員工畫面限制（無社群綁定入口、不可自行修改 Email）
  await director.step(3, '員工', '展示員工畫面限制（無社群登入綁定、不可修改 Email）')
  await expect(page.getByRole('main').getByText(staffEmail)).toBeVisible()
  await expect(page.getByRole('link', { name: /已綁定的社群帳號/ })).toBeHidden()
  await expect(page.getByRole('link', { name: /登入 Email/ })).toBeHidden()
  await director.pause(1200)

  await member.gotoAccountEdit()
  await expect(page.locator('#displayName')).toBeVisible()
  await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeHidden()
  await expect(page.locator('#newEmail')).toBeHidden()
  await director.pause(1400)

  // 步驟 4：管理員（超級管理員權限）重設員工 LDAP 密碼
  await director.switchRole('超級管理員', '切換為超級管理員重設員工 LDAP 密碼')
  await director.step(4, '超級管理員', '重設員工 LDAP 密碼並取得新臨時密碼')
  clearEmailOtpCooldown(superEmail)
  await mailpit.clearMessages()
  await admin.gotoMembers()
  await member.fillLoginForm(superEmail, PASSWORD)
  await member.submitLogin()
  const resetCode = await mailpit.waitForCode(superEmail)
  await page.locator('#secondFactor').fill(resetCode)
  await page.getByRole('button', { name: '登入' }).click()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/members`))

  await admin.searchMember(staffEmail)
  const staffRowForReset = admin.memberRow(staffEmail)
  await expect(staffRowForReset).toBeVisible()
  await staffRowForReset.getByRole('button', { name: '重設密碼' }).click()
  await admin.confirmPasswordDialog(PASSWORD, '重設密碼')

  const resetPwdNotice = page.getByTestId('employee-temporary-password')
  await expect(resetPwdNotice).toBeVisible()
  const resetTempPassword = (await resetPwdNotice.innerText()).trim()
  expect(resetTempPassword.length).toBeGreaterThan(8)
  await director.pause(1500)

  // 步驟 5：管理員執行員工停權同步至 OpenLDAP
  await director.switchRole('管理員', '切換為管理員執行員工停權同步')
  await director.step(5, '管理員', '執行員工停權並同步停用 OpenLDAP 帳號')
  await admin.gotoMembers()
  await member.fillLoginForm(adminEmail, PASSWORD)
  await member.submitLogin()
  await expect(page).toHaveURL(new RegExp(`${ADMIN_BASE}/members`))

  await admin.searchMember(staffEmail)
  const staffRowForSuspend = admin.memberRow(staffEmail)
  await expect(staffRowForSuspend).toBeVisible()
  await admin.suspendMember(staffRowForSuspend, '員工離職停權同步 OpenLDAP', PASSWORD)
  await expect(staffRowForSuspend).toContainText('・停權')
  expect(hasPwdEndTimeInLdap(staffMemberId)).toBe(true)
  await director.pause(1500)

  // 步驟 6：驗證停權後員工無法再登入
  await director.switchRole('員工', '驗證員工停權後無法再登入')
  await director.step(6, '員工', '以重設後密碼嘗試登入遭停權阻斷')
  await member.gotoLogin()
  await member.fillLoginForm(staffEmail, resetTempPassword)
  await member.submitLogin()
  await expect(page.getByRole('alert')).toBeVisible()
  await director.pause(1500)

  await saveScenarioVideo(page, '06-employee-openldap-lifecycle.webm')
})
