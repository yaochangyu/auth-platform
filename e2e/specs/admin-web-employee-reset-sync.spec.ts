import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { PASSWORD, newEmail, registerAndActivate, login, seedAdmin, enableEmailOtp } from '../support/member-flow'
import { clearEmailVerified, promoteToAdmin, setMemberStatus } from '../support/db-helper'
import { seedLdapEmployee, hasPwdEndTimeInLdap, canBindInLdap } from '../support/ldap-helper'

test.describe.configure({ timeout: 90_000 })

const STAFF_PASSWORD = 'Staff@Ldap2026!'

async function signInAsRole(
  page: Page,
  mailpit: MailpitClient,
  role: 'admin' | 'super_admin',
  options: { with2fa?: boolean; seed?: boolean } = {},
) {
  const { with2fa = role === 'super_admin', seed = true } = options
  const email = newEmail()
  const member = new MemberPage(page)
  if (seed) await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email, role)
  await login(member, email)
  if (with2fa) {
    await enableEmailOtp(member, mailpit, email)
  }
  return { email, member }
}

test.describe('admin-web 員工密碼重設、改 Email 與停權同步 OpenLDAP（#128）', () => {
  test('一般 admin 搜尋到員工時看不到「重設密碼」與「修改 Email」，super_admin 看得到', async ({ page, browser, mailpit }) => {
    const staffEmail = newEmail()
    seedLdapEmployee({ email: staffEmail, password: STAFF_PASSWORD, emailVerified: true })

    await signInAsRole(page, mailpit, 'admin', { with2fa: false })
    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(staffEmail)

    const row = admin.memberRow(staffEmail)
    await expect(row).toBeVisible()
    await expect(row.getByRole('button', { name: '停權', exact: true })).toBeVisible()
    await expect(row.getByRole('button', { name: '重設密碼' })).toHaveCount(0)
    await expect(row.getByRole('button', { name: '修改 Email' })).toHaveCount(0)

    const superCtx = await browser.newContext()
    const superPage = await superCtx.newPage()
    try {
      await signInAsRole(superPage, mailpit, 'super_admin', { seed: false })
      const superAdmin = new AdminPage(superPage)
      await superAdmin.gotoMembers()
      await superAdmin.searchMember(staffEmail)
      const superRow = superAdmin.memberRow(staffEmail)
      await expect(superRow).toBeVisible()
      await expect(superRow.getByRole('button', { name: '重設密碼' })).toBeVisible()
      await expect(superRow.getByRole('button', { name: '修改 Email' })).toBeVisible()
    } finally {
      await superCtx.close()
    }
  })

  test('super_admin 搜尋到 LDAP 來源的 admin 看得到「重設密碼」與「修改 Email」，一般 admin 看不到；database 來源的 admin 兩者皆看不到（#161）', async ({ page, browser, mailpit }) => {
    const ldapAdminEmail = newEmail()
    const dbAdminEmail = newEmail()
    seedLdapEmployee({ email: ldapAdminEmail, password: STAFF_PASSWORD, emailVerified: true })
    promoteToAdmin(ldapAdminEmail, 'admin')

    await signInAsRole(page, mailpit, 'admin', { with2fa: false })
    const adminMember = new MemberPage(page)
    await registerAndActivate(adminMember, mailpit, dbAdminEmail)
    promoteToAdmin(dbAdminEmail, 'admin')

    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(ldapAdminEmail)
    const ldapRowForAdmin = admin.memberRow(ldapAdminEmail)
    await expect(ldapRowForAdmin).toBeVisible()
    await expect(ldapRowForAdmin.getByText('管理員須先至管理員頁撤銷或降級後才能停權／復權')).toBeVisible()
    await expect(ldapRowForAdmin.getByRole('button', { name: '重設密碼' })).toHaveCount(0)
    await expect(ldapRowForAdmin.getByRole('button', { name: '修改 Email' })).toHaveCount(0)

    const superCtx = await browser.newContext()
    const superPage = await superCtx.newPage()
    try {
      await signInAsRole(superPage, mailpit, 'super_admin', { seed: false })
      const superAdmin = new AdminPage(superPage)
      await superAdmin.gotoMembers()

      await superAdmin.searchMember(dbAdminEmail)
      const dbRowForSuper = superAdmin.memberRow(dbAdminEmail)
      await expect(dbRowForSuper).toBeVisible()
      await expect(dbRowForSuper.getByText('管理員須先至管理員頁撤銷或降級後才能停權／復權')).toBeVisible()
      await expect(dbRowForSuper.getByRole('button', { name: '重設密碼' })).toHaveCount(0)
      await expect(dbRowForSuper.getByRole('button', { name: '修改 Email' })).toHaveCount(0)

      await superAdmin.searchMember(ldapAdminEmail)
      const ldapRowForSuper = superAdmin.memberRow(ldapAdminEmail)
      await expect(ldapRowForSuper).toBeVisible()
      await expect(ldapRowForSuper.getByRole('button', { name: '重設密碼' })).toBeVisible()
      await expect(ldapRowForSuper.getByRole('button', { name: '修改 Email' })).toBeVisible()
    } finally {
      await superCtx.close()
    }
  })

  test('super_admin 重設員工密碼：一次性臨時密碼只顯示一次，員工可用該密碼登入並強制改密碼', async ({ page, browser, mailpit }) => {
    const staffEmail = newEmail()
    seedLdapEmployee({ email: staffEmail, password: STAFF_PASSWORD, emailVerified: true })

    await signInAsRole(page, mailpit, 'super_admin')
    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(staffEmail)

    const row = admin.memberRow(staffEmail)
    await expect(row).toBeVisible()
    await row.getByRole('button', { name: '重設密碼' }).click()
    await admin.confirmPasswordDialog(PASSWORD, '重設密碼')

    const tempPwdNotice = page.getByTestId('employee-temporary-password')
    await expect(tempPwdNotice).toBeVisible()
    const tempPassword = (await tempPwdNotice.innerText()).trim()
    expect(tempPassword.length).toBeGreaterThan(8)

    await page.reload()
    await expect(page.getByRole('heading', { name: '會員' })).toBeVisible()
    await expect(page.getByTestId('employee-temporary-password')).toHaveCount(0)

    const staffCtx = await browser.newContext()
    const staffPage = await staffCtx.newPage()
    try {
      const staffMember = new MemberPage(staffPage)
      await staffMember.gotoLogin()
      await staffMember.fillLoginForm(staffEmail, tempPassword)
      await staffMember.submitLogin()
      await expect(staffPage).toHaveURL(/\/password-expired$/)
      await expect(staffPage.getByRole('heading', { name: '請設定新密碼' })).toBeVisible()
    } finally {
      await staffCtx.close()
    }
  })

  test('super_admin 修改員工 Email（含作廢未驗證佔用帳號）：更新後以新 Email 搜尋得到且舊 Session 失效', async ({ page, browser, mailpit }) => {
    const staffEmail = newEmail()
    const targetEmail = newEmail()
    seedLdapEmployee({ email: staffEmail, password: STAFF_PASSWORD, emailVerified: true })

    // 準備未驗證一般帳號佔用目標 Email，並讓員工先登入建立 Session
    const guestCtx = await browser.newContext()
    const guestPage = await guestCtx.newPage()
    const staffCtx = await browser.newContext()
    const staffPage = await staffCtx.newPage()
    try {
      const guest = new MemberPage(guestPage)
      await registerAndActivate(guest, mailpit, targetEmail)
      setMemberStatus(targetEmail, 0)
      clearEmailVerified(targetEmail)

      const staffMember = new MemberPage(staffPage)
      await staffMember.gotoLogin()
      await staffMember.fillLoginForm(staffEmail, STAFF_PASSWORD)
      await staffMember.submitLogin()
      await expect(staffPage).toHaveURL(/\/member$/)

      await signInAsRole(page, mailpit, 'super_admin')
      const admin = new AdminPage(page)
      await admin.gotoMembers()
      await admin.searchMember(staffEmail)

      const row = admin.memberRow(staffEmail)
      await expect(row).toBeVisible()
      await row.getByRole('button', { name: '修改 Email' }).click()

      const dialog = page.getByRole('dialog')
      await dialog.getByLabel('新 Email').fill(targetEmail)
      await dialog.getByLabel(/目前密碼/).fill(PASSWORD)
      await dialog.getByRole('button', { name: '確定修改' }).click()

      const conflictDialog = page.getByRole('alertdialog')
      await expect(conflictDialog).toBeVisible()
      await conflictDialog.getByRole('button', { name: /作廢.*修改/ }).click()

      await expect(page.getByRole('status')).toContainText(targetEmail)
      await admin.searchMember(targetEmail)
      await expect(admin.memberRow(targetEmail)).toBeVisible()

      // 原員工 Session 應已失效
      const profileRes = await staffMember.api('GET', '/api/v1/member/profile')
      expect(profileRes.status).toBe(401)
    } finally {
      await guestCtx.close()
      await staffCtx.close()
    }
  })

  test('停權與復權 LDAP 員工會同步 OpenLDAP pwdEndTime 並阻斷／恢復 LDAP bind', async ({ page, mailpit }) => {
    const staffEmail = newEmail()
    const { memberId } = seedLdapEmployee({ email: staffEmail, password: STAFF_PASSWORD, emailVerified: true })

    await signInAsRole(page, mailpit, 'super_admin')
    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(staffEmail)

    const row = admin.memberRow(staffEmail)
    await expect(row).toBeVisible()
    await admin.suspendMember(row, '離職同步測試', PASSWORD)
    await expect(row.getByRole('button', { name: '復權', exact: true })).toBeVisible()
    expect(hasPwdEndTimeInLdap(memberId)).toBe(true)
    expect(canBindInLdap(memberId, STAFF_PASSWORD)).toBe(false)

    await admin.reinstateMember(row, PASSWORD, '復職同步測試')
    await expect(row.getByRole('button', { name: '停權', exact: true })).toBeVisible()
    expect(hasPwdEndTimeInLdap(memberId)).toBe(false)
    expect(canBindInLdap(memberId, STAFF_PASSWORD)).toBe(true)
  })

  test('停權與修改員工 Email 回應 directorySynced: false 時畫面顯示「目錄尚未同步」提示（A7）', async ({ page, mailpit }) => {
    const staffEmail = newEmail()
    const newStaffEmail = newEmail()
    const { memberId } = seedLdapEmployee({ email: staffEmail, password: STAFF_PASSWORD, emailVerified: true })

    await signInAsRole(page, mailpit, 'super_admin')
    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(staffEmail)

    const row = admin.memberRow(staffEmail)
    await expect(row).toBeVisible()

    // 以 page.route 攔截停權回應改寫為 directorySynced: false，避免停止共用 openldap（不用 route.fetch 以免 Node 端無法解析 1111.com.tw）
    await page.route('**/api/v1/admin/members/suspensions', async (route) => {
      const json = {
        member: {
          memberId,
          email: staffEmail,
          displayName: staffEmail.split('@')[0],
          status: 'Suspended',
          isAdministrator: false,
          role: 'employee',
          authSource: 'ldap',
          createdAt: new Date().toISOString(),
        },
        suspendedApplications: [],
        circuitBreaker: { revokedApiKeys: 0, revokedAuthorizations: 0, revokedTokens: 0 },
        directorySynced: false,
      }
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(json) })
    })
    await admin.suspendMember(row, '模擬同步失敗', PASSWORD)
    await expect(row.getByRole('button', { name: '復權', exact: true })).toBeVisible()
    await expect(page.getByRole('status')).toContainText('目錄尚未同步')
    await page.unroute('**/api/v1/admin/members/suspensions')

    // 以 page.route 攔截修改員工 Email 回應為 directorySynced: false
    await page.route('**/api/v1/admin/employees/email-changes', async (route) => {
      const json = {
        member: {
          memberId,
          email: newStaffEmail,
          displayName: staffEmail.split('@')[0],
          status: 'Suspended',
          isAdministrator: false,
          role: 'employee',
          authSource: 'ldap',
          createdAt: new Date().toISOString(),
        },
        directorySynced: false,
      }
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(json) })
    })
    await row.getByRole('button', { name: '修改 Email' }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('新 Email').fill(newStaffEmail)
    await dialog.getByLabel(/目前密碼/).fill(PASSWORD)
    await dialog.getByRole('button', { name: '確定修改' }).click()
    await expect(page.getByRole('status')).toContainText('目錄尚未同步')
  })
})
