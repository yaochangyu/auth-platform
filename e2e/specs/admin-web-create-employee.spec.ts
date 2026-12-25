import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { PASSWORD, newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin } from '../support/db-helper'

test.describe.configure({ mode: 'serial', timeout: 90_000 })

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

test.describe('admin-web 建立員工帳號與作廢佔用 Email', () => {
  test('一般 admin 看不到建立員工帳號操作，super_admin 看得到', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'admin', { with2fa: false })
    const admin = new AdminPage(page)
    await admin.gotoMembers()

    // 先等頁面載入完成再斷言不顯示，避免假綠
    await expect(page.getByRole('heading', { name: '會員' })).toBeVisible()
    await expect(page.getByRole('button', { name: '搜尋' })).toBeVisible()
    await expect(page.getByRole('button', { name: '建立員工帳號' })).toHaveCount(0)

    const superCtx = await browser.newContext()
    const superPage = await superCtx.newPage()
    try {
      await signInAsRole(superPage, mailpit, 'super_admin', { seed: false })
      const superAdmin = new AdminPage(superPage)
      await superAdmin.gotoMembers()
      await expect(superPage.getByRole('heading', { name: '會員' })).toBeVisible()
      await expect(superPage.getByRole('button', { name: '建立員工帳號' })).toBeVisible()
    } finally {
      await superCtx.close()
    }
  })

  test('super_admin 建立員工帳號：臨時密碼只顯示一次，員工可用該臨時密碼首次登入強制改密碼', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin')
    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await expect(page.getByRole('heading', { name: '會員' })).toBeVisible()

    const staffEmail = newEmail()
    await page.getByRole('button', { name: '建立員工帳號' }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('員工 Email').fill(staffEmail)
    await dialog.getByLabel('顯示名稱').fill('王小明')
    await dialog.locator('#currentPassword').fill(PASSWORD)
    await dialog.getByRole('button', { name: '確定建立' }).click()

    const tempPwdNotice = page.getByTestId('employee-temporary-password')
    await expect(tempPwdNotice).toBeVisible()
    const tempPassword = (await tempPwdNotice.innerText()).trim()
    expect(tempPassword.length).toBeGreaterThan(8)

    // 重新整理後臨時密碼不再顯示
    await page.reload()
    await expect(page.getByRole('heading', { name: '會員' })).toBeVisible()
    await expect(page.getByTestId('employee-temporary-password')).toHaveCount(0)

    // 員工可用臨時密碼在 member-web 登入並導向強制改密碼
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

    // 稽核紀錄頁可依 member.ldap_create 下拉篩選，且結果每筆皆為該動作
    await admin.gotoAuditLogs()
    await expect(page.getByRole('heading', { name: '稽核紀錄' })).toBeVisible()
    await admin.searchLogs('member.ldap_create')
    await expect(page.locator('main ul > li').first()).toBeVisible()
    const createLogs = await admin.getLogItems()
    expect(createLogs.length).toBeGreaterThan(0)
    for (const text of createLogs) {
      expect(text).toContain('member.ldap_create')
    }
  })

  test('公司 Email 被未驗證一般帳號佔用時，衝突對話框可作廢其 Email 並完成建立；已驗證者不可作廢', async ({ page, browser, mailpit }) => {
    await signInAsRole(page, mailpit, 'super_admin')

    // 準備一個未驗證 (Pending) 與一個已驗證 (Active) 一般帳號
    const pendingEmail = newEmail()
    const verifiedEmail = newEmail()
    const guestCtx = await browser.newContext()
    const guestPage = await guestCtx.newPage()
    try {
      const guest = new MemberPage(guestPage)
      await guest.gotoRegister()
      await guest.fillRegisterForm({ email: pendingEmail, displayName: 'Pending User', password: PASSWORD })
      await guest.submitRegister()
      await expect(guestPage.getByText('會員狀態：Pending')).toBeVisible()
      await registerAndActivate(guest, mailpit, verifiedEmail)
    } finally {
      await guestCtx.close()
    }

    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await expect(page.getByRole('heading', { name: '會員' })).toBeVisible()

    // 1) 撞到已驗證帳號：顯示不可作廢提示，沒有作廢按鈕
    await page.getByRole('button', { name: '建立員工帳號' }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('員工 Email').fill(verifiedEmail)
    await dialog.getByLabel('顯示名稱').fill('衝突員工')
    await dialog.locator('#currentPassword').fill(PASSWORD)
    await dialog.getByRole('button', { name: '確定建立' }).click()

    await expect(dialog.getByRole('alert')).toContainText('已驗證')
    await expect(page.getByRole('button', { name: /作廢.*建立/ })).toHaveCount(0)

    // 2) 撞到未驗證 Pending 帳號：顯示衝突對話框，確認作廢並建立後成功顯示臨時密碼
    await dialog.getByLabel('員工 Email').fill(pendingEmail)
    await dialog.getByRole('button', { name: '確定建立' }).click()

    const conflictDialog = page.getByRole('alertdialog')
    await expect(conflictDialog).toBeVisible()
    await expect(conflictDialog).toContainText('Pending')
    await conflictDialog.getByRole('button', { name: /作廢.*建立/ }).click()

    await expect(page.getByTestId('employee-temporary-password')).toBeVisible()

    // 稽核紀錄頁可依 member.email_void 下拉篩選，且結果每筆皆為該動作
    await admin.gotoAuditLogs()
    await expect(page.getByRole('heading', { name: '稽核紀錄' })).toBeVisible()
    await admin.searchLogs('member.email_void')
    await expect(page.locator('main ul > li').first()).toBeVisible()
    const voidLogs = await admin.getLogItems()
    expect(voidLogs.length).toBeGreaterThan(0)
    for (const text of voidLogs) {
      expect(text).toContain('member.email_void')
    }
  })
})
