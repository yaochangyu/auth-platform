import crypto from 'node:crypto'
import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { PASSWORD, newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin, seedMissingMemberDriftAuditLog } from '../support/db-helper'

test.describe.configure({ timeout: 90_000 })

async function signInMember(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const { id } = (await member.api('GET', '/api/v1/member/profile')).body
  return { email, memberId: id as string }
}

async function signInAdmin(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email, 'admin')
  await login(member, email)
  const { id } = (await member.api('GET', '/api/v1/member/profile')).body
  return { email, memberId: id as string }
}

test.describe('admin-web 稽核紀錄顯示 Email 與帳號類型（#190）', () => {
  test('稽核頁顯示操作人與會員目標的 Email 及帳號類型，且仍看得到 ID', async ({ page, browser, mailpit }) => {
    const { email: adminEmail, memberId: adminId } = await signInAdmin(page, mailpit)

    const targetCtx = await browser.newContext()
    const targetPage = await targetCtx.newPage()
    let targetEmail: string
    let targetMemberId: string
    try {
      ;({ email: targetEmail, memberId: targetMemberId } = await signInMember(targetPage, mailpit))
    } finally {
      await targetCtx.close()
    }

    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(targetEmail)
    const row = admin.memberRow(targetEmail)
    await expect(row).toBeVisible()
    await admin.suspendMember(row, 'E2E 稽核顯示測試', PASSWORD)
    await expect(row).toContainText('・停權')

    await admin.gotoAuditLogs({ targetId: targetMemberId })
    const item = page.locator('main ul > li').first()
    await expect(item).toBeVisible()
    await expect(page.getByText('載入中...')).toHaveCount(0)

    const actorTargetLine = item.locator('p', { hasText: '操作人：' })
    await expect(actorTargetLine).toContainText(adminEmail)
    await expect(actorTargetLine).toContainText(adminId)
    await expect(actorTargetLine).toContainText(/(database|資料庫|一般)/)
    await expect(actorTargetLine).toContainText(targetEmail)
    await expect(actorTargetLine).toContainText(targetMemberId)
  })

  test('查無會員（系統操作與不存在會員）時欄位為空不顯示多餘文字，且不影響同頁其他列', async ({ page, browser, mailpit }) => {
    const { email: adminEmail, memberId: adminId } = await signInAdmin(page, mailpit)

    const targetCtx = await browser.newContext()
    const targetPage = await targetCtx.newPage()
    let targetEmail: string
    let targetMemberId: string
    try {
      ;({ email: targetEmail, memberId: targetMemberId } = await signInMember(targetPage, mailpit))
    } finally {
      await targetCtx.close()
    }

    const admin = new AdminPage(page)
    await admin.gotoMembers()
    await admin.searchMember(targetEmail)
    const row = admin.memberRow(targetEmail)
    await expect(row).toBeVisible()
    await admin.suspendMember(row, 'E2E 混合列稽核測試', PASSWORD)
    await expect(row).toContainText('・停權')

    const missingTargetId = crypto.randomUUID()
    seedMissingMemberDriftAuditLog(missingTargetId)

    await admin.gotoAuditLogs()
    const items = page.locator('main ul > li')
    await expect(items.first()).toBeVisible()
    await expect(page.getByText('載入中...')).toHaveCount(0)

    const driftItem = items.filter({ hasText: missingTargetId })
    await expect(driftItem).toHaveCount(1)
    const driftLine = driftItem.locator('p', { hasText: '操作人：' })
    await expect(driftLine).toContainText('00000000-0000-0000-0000-000000000000')
    await expect(driftLine).toContainText(missingTargetId)
    await expect(driftLine).not.toContainText('undefined')
    await expect(driftLine).not.toContainText('null')

    const disableItem = items.filter({ hasText: targetMemberId }).filter({ hasText: 'member.disable' })
    await expect(disableItem).toHaveCount(1)
    const disableLine = disableItem.locator('p', { hasText: '操作人：' })
    await expect(disableLine).toContainText(adminEmail)
    await expect(disableLine).toContainText(adminId)
    await expect(disableLine).toContainText(/(database|資料庫|一般)/)
    await expect(disableLine).toContainText(targetEmail)
    await expect(disableLine).toContainText(targetMemberId)
  })
})
