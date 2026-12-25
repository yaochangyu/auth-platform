import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MAILPIT_URL } from '../support/mailpit-client'
import { poll } from '../support/poll'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { PASSWORD, newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin, setApplicationStatus, setMemberStatus } from '../support/db-helper'

test.describe.configure({ timeout: 90_000 })

async function signInMember(page: Page, mailpit: MailpitClient, options: { seed?: boolean } = {}) {
  const { seed = false } = options
  const email = newEmail()
  const member = new MemberPage(page)
  if (seed) await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const { id } = (await member.api('GET', '/api/v1/member/profile')).body
  return { email, memberId: id as string, member }
}

async function signInAdmin(page: Page, mailpit: MailpitClient, role: 'admin' | 'super_admin' = 'admin') {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email, role)
  await login(member, email)
  if (role === 'super_admin') {
    await member.gotoTwoFactor()
    await expect(member.page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()
    await member.page.locator('#password').fill(PASSWORD)
    await member.page.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
    const code = await mailpit.waitForCode(email)
    await member.page.locator('#enableEmailCode').fill(code)
    await member.page.getByRole('button', { name: '綁定', exact: true }).click()
    await expect(member.page.locator('section', { hasText: '請立即抄下復原碼' })).toBeVisible()
  }
  const { id } = (await member.api('GET', '/api/v1/member/profile')).body
  return { email, memberId: id as string, member }
}

async function createApp(page: Page, email: string, name = `E2E 停權測試 ${Date.now()}`) {
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await dev.fillAppForm({ name, description: 'E2E 測試用應用', contactEmail: email })
  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  return { id: page.url().split('/').pop()!, name }
}

async function waitForMailSubject(to: string, exactSubject: string) {
  return poll(async () => {
    const res = await fetch(`${MAILPIT_URL}/search?query=${encodeURIComponent(`to:${to}`)}`)
    const { messages } = (await res.json()) as { messages?: { Subject: string }[] }
    return messages?.find((m) => m.Subject === exactSubject)?.Subject
  }, `${to} 主旨為「${exactSubject}」的信件`)
}

test.describe('會員管理導覽、代理與搜尋', () => {
  test('一般 admin 與 super_admin 皆可見「會員」導覽連結並可搜尋會員（經由代理至 identity-api）', async ({ page, browser, mailpit }) => {
    await signInAdmin(page, mailpit, 'admin')

    const targetCtx = await browser.newContext()
    const targetPage = await targetCtx.newPage()
    const { email: targetEmail } = await signInMember(targetPage, mailpit)
    await targetCtx.close()

    const admin = new AdminPage(page)
    await admin.gotoApplications()
    await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
    await expect(admin.getNavMembersLink()).toBeVisible()

    await admin.getNavMembersLink().click()
    await expect(page).toHaveURL(/\/members$/)
    await expect(page.getByRole('heading', { name: /會員/ })).toBeVisible()

    // 查無結果時不應因代理轉錯服務而出現 404 alert
    await admin.searchMember('not-found-user@example.com')
    await expect(page.getByText(/找不到此 Email 的會員/)).toBeVisible()
    await expect(page.getByRole('alert')).toHaveCount(0)

    // 不分大小寫搜尋既有會員
    await admin.searchMember(targetEmail.toUpperCase())
    const row = admin.memberRow(targetEmail)
    await expect(row).toBeVisible()
    await expect(row).toContainText('啟用中')
    await expect(row).toContainText('會員')
  })
})

test.describe('會員停權與連帶斷路（成功路徑）', () => {
  test('停權 Active 一般會員：更新狀態、連帶停用 Active 應用、撤銷 Session、寫入稽核與寄信', async ({ page, browser, mailpit }) => {
    await signInAdmin(page, mailpit, 'admin')

    const targetCtx = await browser.newContext()
    const targetPage = await targetCtx.newPage()
    try {
      const { email: targetEmail, memberId: targetMemberId } = await signInMember(targetPage, mailpit)
      const activeApp = await createApp(targetPage, targetEmail, `Active應用-${Date.now()}`)
      const pendingApp = await createApp(targetPage, targetEmail, `Pending應用-${Date.now()}`)
      setApplicationStatus(activeApp.id, 0) // Active

      const admin = new AdminPage(page)
      await admin.gotoMembers()
      await admin.searchMember(targetEmail)
      const row = admin.memberRow(targetEmail)
      await expect(row).toBeVisible()

      await admin.suspendMember(row, 'E2E 測試：違規停權', PASSWORD)

      await expect(page.getByRole('status')).toContainText(activeApp.name)
      await expect(page.getByRole('status')).toContainText(/已作廢 \d+ 把 API Key/)
      await expect(row).toContainText('停權')
      await expect(row.getByRole('button', { name: '停權', exact: true })).toHaveCount(0)
      await expect(row.getByRole('button', { name: '復權', exact: true })).toBeVisible()

      // 對象舊 Session/Token 立即失效，重新載入應被導向登入頁
      await targetPage.reload()
      await expect(targetPage).toHaveURL(/\/login/)

      // 對象收到停權通知信
      await waitForMailSubject(targetEmail, '您的帳號已被停權')

      // 稽核紀錄應包含 member.disable
      await admin.gotoAuditLogs({ targetId: targetMemberId })
      await admin.searchLogs('member.disable')
      const items = page.locator('main ul > li')
      await expect(items).toHaveCount(1)
      await expect(items).toContainText('member.disable')

      // 連帶斷路：Active 應用變為已停用；PendingReview 應用維持待審核
      await admin.gotoAppDetail(activeApp.id)
      await expect(page.getByText('已停用', { exact: true })).toBeVisible()

      await admin.gotoAppDetail(pendingApp.id)
      await expect(page.getByText('待審核', { exact: true })).toBeVisible()
    } finally {
      await targetCtx.close()
    }
  })
})

test.describe('會員復權（成功路徑）', () => {
  test('復權 Suspended 會員：恢復為啟用中、提示仍停用中應用不自動恢復、寫入稽核與寄信', async ({ page, browser, mailpit }) => {
    await signInAdmin(page, mailpit, 'admin')

    const targetCtx = await browser.newContext()
    const targetPage = await targetCtx.newPage()
    const { email: targetEmail, memberId: targetMemberId } = await signInMember(targetPage, mailpit)
    const activeApp = await createApp(targetPage, targetEmail, `斷路後不自動恢復-${Date.now()}`)
    setApplicationStatus(activeApp.id, 0) // Active
    await targetCtx.close()

    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(targetEmail)
    const row = admin.memberRow(targetEmail)
    await expect(row).toBeVisible()

    // 先停權（連帶斷路 activeApp）
    await admin.suspendMember(row, 'E2E 測試：先停權再復權', PASSWORD)
    await expect(row).toContainText('停權')

    // 再復權
    await admin.reinstateMember(row, PASSWORD, 'E2E 測試：確認改善復權')
    await expect(row).toContainText('啟用中')
    await expect(row.getByRole('button', { name: '停權', exact: true })).toBeVisible()
    await expect(row.getByRole('button', { name: '復權', exact: true })).toHaveCount(0)

    // 提示仍為停用中的應用（不自動恢復）
    await expect(page.getByRole('status')).toContainText(activeApp.name)

    // 對象收到復權通知信
    await waitForMailSubject(targetEmail, '您的帳號已恢復使用')

    // 稽核紀錄應包含 member.enable
    await admin.gotoAuditLogs({ targetId: targetMemberId })
    await admin.searchLogs('member.enable')
    await expect(page.locator('main ul > li')).toHaveCount(1)
    await expect(page.locator('main ul > li')).toContainText('member.enable')

    // 該應用仍為已停用（不會因復權自動恢復）
    await admin.gotoAppDetail(activeApp.id)
    await expect(page.getByText('已停用', { exact: true })).toBeVisible()

    // 會員復權後可重新登入
    const reloginCtx = await browser.newContext()
    const reloginPage = await reloginCtx.newPage()
    try {
      await login(new MemberPage(reloginPage), targetEmail)
      await expect(reloginPage).not.toHaveURL(/\/login/)
    } finally {
      await reloginCtx.close()
    }
  })
})

test.describe('會員停權與復權失敗路徑', () => {
  test('待驗證（Pending）會員與管理員帳號不可直接停權', async ({ page, browser, mailpit }) => {
    const { email: selfEmail } = await signInAdmin(page, mailpit, 'admin')

    // 建立 Pending 會員
    const pendingCtx = await browser.newContext()
    const pendingPage = await pendingCtx.newPage()
    const pendingEmail = newEmail()
    const pendingMember = new MemberPage(pendingPage)
    await pendingMember.gotoRegister()
    await pendingMember.fillRegisterForm({ email: pendingEmail, displayName: '待驗證會員', password: PASSWORD })
    await pendingMember.submitRegister()
    await expect(pendingPage.getByRole('heading', { name: /請驗證/ })).toBeVisible()
    await pendingCtx.close()

    // 建立另一位一般 admin
    const otherAdminCtx = await browser.newContext()
    const otherAdminPage = await otherAdminCtx.newPage()
    const { email: otherAdminEmail } = await signInMember(otherAdminPage, mailpit)
    promoteToAdmin(otherAdminEmail, 'admin')
    await otherAdminCtx.close()

    const admin = new AdminPage(page)
    await admin.gotoMembers()

    // 1. Pending 會員：先確認列已載入，再斷言沒有停權按鈕
    await admin.searchMember(pendingEmail)
    const pendingRow = admin.memberRow(pendingEmail)
    await expect(pendingRow).toBeVisible()
    await expect(pendingRow).toContainText('待驗證')
    await expect(pendingRow.getByRole('button', { name: '停權', exact: true })).toHaveCount(0)
    await expect(pendingRow.getByRole('button', { name: '復權', exact: true })).toHaveCount(0)

    // 2. 其他管理員：先確認列已載入，再斷言沒有停權按鈕
    await admin.searchMember(otherAdminEmail)
    const adminRow = admin.memberRow(otherAdminEmail)
    await expect(adminRow).toBeVisible()
    await expect(adminRow.getByRole('button', { name: '停權', exact: true })).toHaveCount(0)

    // 3. 自己：先確認列已載入，再斷言沒有停權按鈕
    await admin.searchMember(selfEmail)
    const selfRow = admin.memberRow(selfEmail)
    await expect(selfRow).toBeVisible()
    await expect(selfRow.getByRole('button', { name: '停權', exact: true })).toHaveCount(0)
  })

  test('停權時輸入錯誤密碼顯示錯誤，不變更會員狀態；未填原因時不可送出', async ({ page, browser, mailpit }) => {
    await signInAdmin(page, mailpit, 'admin')

    const targetCtx = await browser.newContext()
    const targetPage = await targetCtx.newPage()
    const { email: targetEmail } = await signInMember(targetPage, mailpit)
    await targetCtx.close()

    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(targetEmail)
    const row = admin.memberRow(targetEmail)
    await expect(row).toBeVisible()

    // 未填原因時「確定停權」按鈕應為停用
    await row.getByRole('button', { name: '停權', exact: true }).click()
    const dialog = page.getByRole('alertdialog')
    await dialog.locator('#currentPassword').fill(PASSWORD)
    await expect(dialog.getByRole('button', { name: '確定停權' })).toBeDisabled()
    await dialog.getByRole('button', { name: '取消' }).click()

    // 輸入錯誤密碼應顯示錯誤且狀態維持啟用中
    await admin.suspendMember(row, 'E2E 測試：錯誤密碼', 'WrongPass!999')
    await expect(page.getByRole('alert')).toContainText('目前密碼不正確')
    await expect(row).toContainText('啟用中')

    await page.reload()
    await admin.searchMember(targetEmail)
    await expect(admin.memberRow(targetEmail)).toContainText('啟用中')
  })
})

test.describe('應用清單與詳情顯示擁有者停權（ownerStatus）', () => {
  test('清單與詳情正確顯示擁有者停權標記，且擁有者停權期間不可核准或取消停用應用', async ({ page, browser, mailpit }) => {
    await signInAdmin(page, mailpit, 'admin')

    // 擁有者 A（Active）與應用
    const ctxA = await browser.newContext()
    const pageA = await ctxA.newPage()
    const { email: emailA } = await signInMember(pageA, mailpit)
    const appA = await createApp(pageA, emailA, `正常擁有者應用-${Date.now()}`)
    await ctxA.close()

    // 擁有者 B（停權）與兩個應用（PendingReview 與 Suspended）
    const ctxB = await browser.newContext()
    const pageB = await ctxB.newPage()
    const { email: emailB } = await signInMember(pageB, mailpit)
    const appBPending = await createApp(pageB, emailB, `停權擁有者待審-${Date.now()}`)
    const appBSuspended = await createApp(pageB, emailB, `停權擁有者停用-${Date.now()}`)
    setApplicationStatus(appBSuspended.id, 2) // Suspended
    setMemberStatus(emailB, 2) // Suspended
    await ctxB.close()

    const admin = new AdminPage(page)
    await admin.gotoApplications()
    // 先確認頁面與清單項目載入完成，再斷言不顯示
    await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
    const itemA = page.locator('main ul > li', { hasText: appA.name })
    const itemBPending = page.locator('main ul > li', { hasText: appBPending.name })
    await expect(itemA).toBeVisible()
    await expect(itemBPending).toBeVisible()

    await expect(itemA).not.toContainText('擁有者已停權')
    await expect(itemBPending).toContainText('擁有者已停權')

    // 擁有者正常的應用詳情頁：先確認載入完成，再斷言不顯示擁有者停權標記
    await admin.gotoAppDetail(appA.id)
    await expect(page.getByRole('heading', { name: appA.name })).toBeVisible()
    await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
    await expect(page.locator('main')).not.toContainText('擁有者已停權')

    // 擁有者已停權的待審核應用詳情頁：顯示擁有者已停權且無法核准
    await admin.gotoAppDetail(appBPending.id)
    await expect(page.getByRole('heading', { name: appBPending.name })).toBeVisible()
    await expect(page.locator('main')).toContainText('擁有者已停權')
    await expect(page.getByRole('button', { name: '核准上線' })).toBeDisabled()

    // 擁有者已停權的已停用應用詳情頁：顯示擁有者已停權且無法取消停用
    await admin.gotoAppDetail(appBSuspended.id)
    await expect(page.getByRole('heading', { name: appBSuspended.name })).toBeVisible()
    await expect(page.locator('main')).toContainText('擁有者已停權')
    await expect(page.getByRole('button', { name: '取消停用' })).toBeDisabled()
  })
})
