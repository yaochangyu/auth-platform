import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MAILPIT_URL } from '../support/mailpit-client'
import { poll } from '../support/poll'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { PASSWORD, newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin, setMemberStatus } from '../support/db-helper'

async function enableEmailOtp(member: MemberPage, mailpit: MailpitClient, email: string) {
  await member.gotoTwoFactor()
  await expect(member.page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()
  await member.page.locator('#password').fill(PASSWORD)
  await member.page.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
  const code = await mailpit.waitForCode(email)
  await member.page.locator('#enableEmailCode').fill(code)
  await member.page.getByRole('button', { name: '綁定', exact: true }).click()
  await expect(member.page.locator('section', { hasText: '請立即抄下復原碼' })).toBeVisible()
}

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

async function waitForMailSubject(to: string, exactSubject: string) {
  return poll(async () => {
    const res = await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${to}`)}`)
    const { messages } = (await res.json()) as { messages?: { Subject: string }[] }
    return messages?.find((m) => m.Subject === exactSubject)?.Subject
  }, `${to} 主旨為「${exactSubject}」的信件`)
}

test.describe('角色顯示與權限區分', () => {
  test('super_admin 進入管理員頁可看到每位管理員角色，且自己不可撤銷或降級', async ({ page, browser, mailpit }) => {
    const { email: superEmail } = await signInAsRole(page, mailpit, 'super_admin', { seed: false })

    const otherContext = await browser.newContext()
    const otherPage = await otherContext.newPage()
    const { email: adminEmail } = await signInAsRole(otherPage, mailpit, 'admin', { with2fa: false, seed: false })
    await otherContext.close()

    const admin = new AdminPage(page)
    await admin.gotoApplications()
    await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
    await expect(admin.getNavAdminLink()).toBeVisible()

    await admin.getNavAdminLink().click()
    await expect(page.getByRole('heading', { name: '管理員', exact: true })).toBeVisible()

    const selfRow = admin.administratorRow(superEmail)
    await expect(selfRow).toBeVisible()
    await expect(selfRow).toContainText(/超級管理員|super_admin/)
    await expect(selfRow.getByRole('button', { name: '撤銷' })).toHaveCount(0)
    await expect(selfRow.getByRole('button', { name: /降級/ })).toHaveCount(0)

    const adminRow = admin.administratorRow(adminEmail)
    await expect(adminRow).toBeVisible()
    await expect(adminRow).toContainText(/一般管理員|管理員|admin/)
    await expect(adminRow).not.toContainText(/超級管理員|super_admin/)
  })

  test('一般 admin 登入 admin-web 不顯示管理員導覽連結，且無法操作管理員頁', async ({ page, mailpit }) => {
    const { email } = await signInAsRole(page, mailpit, 'admin', { with2fa: false })
    const admin = new AdminPage(page)
    await admin.gotoApplications()

    // 先確認頁面已載入完成再斷言不顯示，避免假綠
    await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
    expect(await admin.getNavIdentity()).toBe(email)
    await expect(admin.getNavAdminLink()).toHaveCount(0)

    await admin.gotoAdministrators()
    await expect(page.getByRole('heading', { name: '指派管理員' })).toHaveCount(0)
    await expect(
      page.getByRole('alert').or(page.getByRole('heading', { name: '全平台應用程式' })),
    ).toBeVisible()
  })
})

test.describe('超級管理員升降操作（成功路徑）', () => {
  test('將 Active 的 admin 升為超級管理員：更新角色、對象舊 Token 失效、寫入 super_admin.grant 稽核與寄信', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin', { seed: false })

    const targetContext = await browser.newContext()
    const targetPage = await targetContext.newPage()
    try {
      const { email: targetEmail } = await signInAsRole(targetPage, mailpit, 'admin', { with2fa: false, seed: false })
      const targetAdmin = new AdminPage(targetPage)
      await targetAdmin.gotoApplications()
      await expect(targetPage.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()

      const admin = new AdminPage(page)
      await admin.gotoAdministrators()
      await expect(page.getByRole('heading', { name: '管理員', exact: true })).toBeVisible()

      const targetRow = admin.administratorRow(targetEmail)
      await expect(targetRow).toBeVisible()
      await targetRow.getByRole('button', { name: '升為超級管理員' }).click()
      await admin.confirmPasswordDialog(PASSWORD, '升為超級管理員')

      await expect(page.getByRole('status')).toContainText(targetEmail)
      await expect(targetRow).toContainText(/超級管理員|super_admin/)
      await expect(targetRow.getByRole('button', { name: '降級為管理員' })).toBeVisible()
      await expect(targetRow.getByRole('button', { name: '撤銷' })).toHaveCount(0)

      // 對象舊 Session/Token 立即失效；因尚未啟用 2FA，重新載入應被導向登入頁或 /two-factor
      await targetPage.reload()
      await expect(targetPage).toHaveURL(/\/(login|two-factor)/)

      await waitForMailSubject(targetEmail, '您已被指派為超級管理員')

      await admin.gotoAuditLogs({ action: 'super_admin.grant' })
      await expect(page.getByRole('heading', { name: '稽核紀錄' })).toBeVisible()
      const logs = (await admin.getLogItems()).join('\n')
      expect(logs).toContain('super_admin.grant')
      expect(logs).toContain(targetEmail)
    } finally {
      await targetContext.close()
    }
  })

  test('將另一位超級管理員降級為一般管理員：降為 admin、寫入 super_admin.revoke 稽核與寄信', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin', { seed: false })

    const targetContext = await browser.newContext()
    const targetPage = await targetContext.newPage()
    try {
      const { email: targetEmail } = await signInAsRole(targetPage, mailpit, 'super_admin', { with2fa: true, seed: false })
      const targetAdmin = new AdminPage(targetPage)
      await targetAdmin.gotoApplications()
      await expect(targetPage.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
      await expect(targetAdmin.getNavAdminLink()).toBeVisible()

      const admin = new AdminPage(page)
      await admin.gotoAdministrators()
      const targetRow = admin.administratorRow(targetEmail)
      await expect(targetRow).toBeVisible()

      await targetRow.getByRole('button', { name: '降級為管理員' }).click()
      await admin.confirmPasswordDialog(PASSWORD, '降級為管理員')

      await expect(page.getByRole('status')).toContainText(targetEmail)
      await expect(targetRow).toContainText(/一般管理員|管理員|admin/)
      await expect(targetRow).not.toContainText(/超級管理員|super_admin/)
      await expect(targetRow.getByRole('button', { name: '升為超級管理員' })).toBeVisible()
      await expect(targetRow.getByRole('button', { name: '撤銷' })).toBeVisible()

      await waitForMailSubject(targetEmail, '您的超級管理員權限已撤銷')

      await admin.gotoAuditLogs({ action: 'super_admin.revoke' })
      await expect(page.getByRole('heading', { name: '稽核紀錄' })).toBeVisible()
      const logs = (await admin.getLogItems()).join('\n')
      expect(logs).toContain('super_admin.revoke')
      expect(logs).toContain(targetEmail)

      // 對象重新載入 admin-web 後仍可看應用程式，但失去管理員導覽連結
      await targetAdmin.gotoApplications()
      await expect(targetPage.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
      await expect(targetAdmin.getNavAdminLink()).toHaveCount(0)
    } finally {
      await targetContext.close()
    }
  })

  test('超級管理員須先降級為一般管理員後才能撤銷管理員權限', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin', { seed: false })

    const targetContext = await browser.newContext()
    const targetPage = await targetContext.newPage()
    const { email: targetEmail } = await signInAsRole(targetPage, mailpit, 'super_admin', { with2fa: true, seed: false })
    await targetContext.close()

    const admin = new AdminPage(page)
    await admin.gotoAdministrators()
    const targetRow = admin.administratorRow(targetEmail)
    await expect(targetRow).toBeVisible()
    await expect(targetRow.getByRole('button', { name: '撤銷' })).toHaveCount(0)

    await targetRow.getByRole('button', { name: '降級為管理員' }).click()
    await admin.confirmPasswordDialog(PASSWORD, '降級為管理員')
    await expect(targetRow.getByRole('button', { name: '撤銷' })).toBeVisible()

    await targetRow.getByRole('button', { name: '撤銷' }).click()
    await admin.confirmPasswordDialog(PASSWORD, '撤銷')
    await expect(admin.administratorRow(targetEmail)).toHaveCount(0)
  })
})

test.describe('升降操作失敗路徑', () => {
  test('升級時輸入錯誤密碼顯示錯誤，不變更角色也不寄通知信', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin', { seed: false })

    const targetContext = await browser.newContext()
    const targetPage = await targetContext.newPage()
    const { email: targetEmail } = await signInAsRole(targetPage, mailpit, 'admin', { with2fa: false, seed: false })
    await targetContext.close()

    const admin = new AdminPage(page)
    await admin.gotoAdministrators()
    const targetRow = admin.administratorRow(targetEmail)
    await expect(targetRow).toBeVisible()

    await targetRow.getByRole('button', { name: '升為超級管理員' }).click()
    await admin.confirmPasswordDialog('WrongPass!999', '升為超級管理員')

    await expect(page.getByRole('alert')).toContainText('目前密碼不正確')

    await page.reload()
    await expect(admin.administratorRow(targetEmail)).toBeVisible()
    await expect(admin.administratorRow(targetEmail).getByRole('button', { name: '升為超級管理員' })).toBeVisible()

    const mailRes = await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${targetEmail}`)}`)
    const { messages } = (await mailRes.json()) as { messages?: { Subject: string }[] }
    expect(messages?.some((m) => m.Subject === '您已被指派為超級管理員')).toBeFalsy()
  })

  test('停權中的 admin 不可升為超級管理員', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin', { seed: false })

    const targetContext = await browser.newContext()
    const targetPage = await targetContext.newPage()
    const { email: targetEmail } = await signInAsRole(targetPage, mailpit, 'admin', { with2fa: false, seed: false })
    await targetContext.close()

    setMemberStatus(targetEmail, 2)

    const admin = new AdminPage(page)
    await admin.gotoAdministrators()
    const targetRow = admin.administratorRow(targetEmail)
    await expect(targetRow).toBeVisible()
    await expect(targetRow).toContainText('停權')
    await expect(targetRow.getByRole('button', { name: '升為超級管理員' })).toHaveCount(0)
  })
})

test.describe('2FA 強制驗證與 two-factor-required 導向', () => {
  test('未啟用 2FA 的超級管理員前往 admin-web 會被導向 member-web /two-factor，啟用後可正常進入', async ({ page, mailpit }) => {
    const { email, member } = await signInAsRole(page, mailpit, 'super_admin', { with2fa: false, seed: false })

    const admin = new AdminPage(page)
    await admin.gotoApplications()

    await expect(page).toHaveURL(/http:\/\/member\.1111\.com\.tw:8080\/two-factor/)
    await expect(page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()

    await enableEmailOtp(member, mailpit, email)
    await admin.gotoApplications()

    await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
    await expect(admin.getNavAdminLink()).toBeVisible()
  })

  test('admin-web 收到 two-factor-required 錯誤時導向 member-web /two-factor', async ({ page, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin', { with2fa: true, seed: false })
    const admin = new AdminPage(page)
    await admin.gotoApplications()
    await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()

    await page.route('**/api/v1/admin/administrators**', (route) =>
      route.fulfill({
        status: 403,
        contentType: 'application/problem+json',
        body: JSON.stringify({
          type: 'https://auth.1111.com.tw/errors/two-factor-required',
          title: '超級管理員須先啟用二階段驗證',
          status: 403,
        }),
      }),
    )

    await admin.getNavAdminLink().click()
    await expect(page).toHaveURL(/http:\/\/member\.1111\.com\.tw:8080\/two-factor/)
  })
})
