import type { Locator, Page } from '@playwright/test'

const BASE = 'http://admin.1111.com.tw:8093'

export class AdminPage {
  constructor(readonly page: Page) {}

  gotoApplications() { return this.page.goto(`${BASE}/applications`) }
  gotoAppDetail(id: string) { return this.page.goto(`${BASE}/applications/${id}`) }
  gotoAdministrators() { return this.page.goto(`${BASE}/administrators`) }
  gotoMembers() { return this.page.goto(`${BASE}/members`) }
  gotoAuditLogs(p: { targetId?: string; action?: string } = {}) {
    const q = new URLSearchParams(Object.entries(p).filter(([, v]) => v) as [string, string][])
    return this.page.goto(`${BASE}/audit-logs${q.size ? `?${q}` : ''}`)
  }

  getNavIdentity() { return this.page.locator('header nav span').last().innerText() }
  getNavAdminLink() { return this.page.locator('header nav').getByRole('link', { name: '管理員' }) }
  getNavMembersLink() { return this.page.locator('header nav').getByRole('link', { name: '會員' }) }

  administratorRow(email: string) {
    return this.page.locator('main ul > li', { hasText: email })
  }

  memberRow(email: string) {
    return this.administratorRow(email)
  }

  async searchMember(email: string) {
    await this.page.locator('#email').fill(email)
    await this.page.getByRole('button', { name: '搜尋' }).click()
  }

  async suspendMember(row: Locator, reason: string, password: string) {
    await row.getByRole('button', { name: '停權', exact: true }).click()
    const dialog = this.page.getByRole('alertdialog')
    await dialog.getByLabel(/原因/).fill(reason)
    await dialog.locator('#currentPassword').fill(password)
    await dialog.getByRole('button', { name: '確定停權' }).click()
  }

  async reinstateMember(row: Locator, password: string, reason?: string) {
    await row.getByRole('button', { name: '復權', exact: true }).click()
    const dialog = this.page.getByRole('alertdialog')
    if (reason !== undefined) await dialog.getByLabel(/原因/).fill(reason)
    await dialog.locator('#currentPassword').fill(password)
    await dialog.getByRole('button', { name: '確定復權' }).click()
  }

  roleBadge(row: Locator, role: '超級管理員' | '管理員') {
    return row.getByText(role, { exact: true })
  }

  async confirmPasswordDialog(password: string, actionLabel: string) {
    const dialog = this.page.getByRole('alertdialog')
    await dialog.locator('#currentPassword').fill(password)
    await dialog.getByRole('button', { name: `確定${actionLabel}` }).click()
  }

  filterByStatus(status: 'PendingReview' | 'Active' | 'Suspended' | 'Rejected' | '') {
    return this.page.locator('#statusFilter').selectOption(status)
  }

  clickApprove() { return this.page.getByRole('button', { name: '核准上線' }).click() }
  async rejectApp(reason: string) {
    if (reason) await this.page.locator('#reason').fill(reason)
    await this.page.getByRole('button', { name: '退件申請' }).click()
  }
  async suspendApp(reason: string) {
    await this.page.locator('#reason').fill(reason)
    await this.page.getByRole('button', { name: '停用應用程式（緊急斷路）' }).click()
    await this.page.getByRole('alertdialog').getByRole('button', { name: '確定停用' }).click()
  }
  clickUnsuspend() { return this.page.getByRole('button', { name: '取消停用' }).click() }

  async searchLogs(action?: string, targetId?: string) {
    if (action !== undefined) await this.page.locator('#action').selectOption(action)
    if (targetId !== undefined) await this.page.locator('#targetId').fill(targetId)
    await this.page.getByRole('button', { name: '查詢' }).click()
  }
  /** 每筆日誌的文字內容 */
  getLogItems() { return this.page.locator('main ul > li').allInnerTexts() }
  clickLogout() { return this.page.getByRole('button', { name: '登出' }).click() }
}
