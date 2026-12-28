import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin, setApplicationStatus, backdatePasswordChangedAt } from '../support/db-helper'
import { seedLdapEmployee } from '../support/ldap-helper'

/** 驗證審核結果通知信帶有台北時間格式且與當下時間誤差在 ±2 分鐘內 */
function expectReviewTimestamp(text: string) {
  const match = text.match(/審核時間：(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})（台北時間）/)
  expect(match).not.toBeNull()
  const parsed = Date.parse(`${match![1].replace(' ', 'T')}+08:00`)
  expect(Math.abs(Date.now() - parsed)).toBeLessThan(120_000)
}

/** 註冊啟用會員（可選升級為管理員）並登入 */
async function signIn(page: Page, mailpit: MailpitClient, admin: boolean) {
  const email = newEmail()
  const member = new MemberPage(page)
  if (admin) await seedAdmin(member, mailpit) // 關閉 /setup；實際登入者維持 admin，不必處理 2FA
  await registerAndActivate(member, mailpit, email)
  if (admin) promoteToAdmin(email) // 須在登入前：role 於換票時寫入 Token
  await login(member, email)
  const { id } = (await member.api('GET', '/api/v1/member/profile')).body
  return { email, memberId: id as string }
}

/** 以開發者後台送出應用申請（待審核），回傳 id */
async function createApp(page: Page, email: string) {
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: `E2E 審核 ${Date.now()}`, description: 'E2E 測試用應用', contactEmail: email })
  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  return page.url().split('/').pop()!
}

test('非管理員存取管理後台被拒絕 (403)', async ({ page, mailpit }) => {
  await seedAdmin(new MemberPage(page), mailpit)
  await signIn(page, mailpit, false)
  await new AdminPage(page).gotoApplications()
  await expect(page.getByRole('alert')).toContainText('此帳號不是平台管理員')
})

test('管理員 SSO 登入、導覽列身分與列表載入', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const admin = new AdminPage(page)
  await admin.gotoApplications()
  await expect(page.getByRole('heading', { name: '全平台應用程式' })).toBeVisible()
  await expect(page.locator('header nav span').last()).toHaveText(email)
  expect(await admin.getNavIdentity()).toBe(email)
  await expect(page.getByRole('alert')).toHaveCount(0)
})

test('待審核應用核准上線', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoApplications()
  await admin.filterByStatus('PendingReview')
  await page.locator(`a[href="/applications/${id}"]`).click()
  // 先確認已換到詳情頁：清單頁的下拉選項與標籤也有「待審核」
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()

  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  const mail = await mailpit.waitForMessage(email, '核准通知')
  expect(mail.From.Name).toBe('Auth Platform 審查中心')
  expect(mail.Text).toContain('http://developer.1111.com.tw:8092/apps')
  expectReviewTimestamp(mail.Text)
})

test('待審核應用退件：顯示退件原因並允許開發者修改後重新送出審核', async ({ page, mailpit }) => {
  const { email, memberId } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  // 未填原因直接退件應被阻擋並顯示原因必填提示
  await admin.rejectApp('')
  await expect(page.getByText('退件必須填寫原因，供申請人修改後重新送審。')).toBeVisible()
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()

  const rejectReason = 'E2E 測試：請補充隱私權政策說明'
  await admin.rejectApp(rejectReason)
  await expect(page.getByText('已退件', { exact: true })).toBeVisible()
  await expect(page.getByText('此申請單已退件，等待申請人修改後重新送出審核。')).toBeVisible()
  await expect(page.getByText(`退件原因：${rejectReason}`)).toBeVisible()

  const mail = await mailpit.waitForMessage(email, '退件通知')
  expect(mail.From.Name).toBe('Auth Platform 審查中心')
  expect(mail.Text).toContain(`退件原因：${rejectReason}`)
  expectReviewTimestamp(mail.Text)

  // 清單頁可依「已退件」篩選查到該應用
  await admin.gotoApplications()
  const [res] = await Promise.all([
    page.waitForResponse((r) => r.url().includes('/api/v1/admin/applications?') && r.url().includes('status=Rejected')),
    admin.filterByStatus('Rejected'),
  ])
  const { items } = await res.json()
  expect(items.every((a: { status: string }) => a.status === 'Rejected')).toBe(true)
  await expect(page.locator(`a[href="/applications/${id}"]`)).toBeVisible()

  // 稽核日誌應記錄退件操作與原因（含建立初始 OAuth 設定共 2 筆）
  await admin.gotoAuditLogs({ targetId: id })
  await expect(page.locator('main ul > li')).toHaveCount(2)
  const logs = (await admin.getLogItems()).join('\n')
  expect(logs).toContain('application.reject')
  expect(logs).toContain(memberId)
  expect(logs).toContain(rejectReason)

  // 開發者後台可見退件狀態與原因，並可修改後重新送出審核
  const dev = new DeveloperPage(page)
  await dev.gotoAppDetail(id)
  await expect(page.getByText('已退件', { exact: true })).toBeVisible()
  await expect(page.getByText(`退件原因：${rejectReason}`)).toBeVisible()
  const updatedPurpose = 'E2E 測試用途（已依退件意見補充）'
  await dev.resubmitApp(updatedPurpose)
  await expect(page.getByText('已重新送出審核申請，目前狀態為「待審核」。')).toBeVisible()
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()
  await page.reload()
  await expect(page.locator('#purpose')).toHaveValue(updatedPurpose)
})

test('緊急斷路停用與取消停用', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)
  setApplicationStatus(id, 0) // 停用僅適用已上線應用；直接改狀態以免多一筆核准稽核紀錄

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await admin.suspendApp('E2E 測試：涉嫌違規緊急斷路')
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await expect(page.getByRole('status')).toContainText(/已作廢 \d+ 把 API Key、\s*\d+ 筆授權/)

  await admin.clickUnsuspend()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
})

test('稽核日誌可查到停用與啟用紀錄', async ({ page, mailpit }) => {
  const { email, memberId } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)
  setApplicationStatus(id, 0) // 停用僅適用已上線應用；直接改狀態以免多一筆核准稽核紀錄

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await admin.suspendApp('E2E 測試：稽核日誌')
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await admin.clickUnsuspend()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  await admin.gotoAuditLogs({ targetId: id })
  await expect(page.locator('main ul > li')).toHaveCount(3)
  const logs = (await admin.getLogItems()).join('\n')
  expect(logs).toContain('application.suspend')
  expect(logs).toContain('application.activate')
  expect(logs).toContain(memberId) // 操作人
  expect(logs).toMatch(/\d{1,2}:\d{2}/) // 時間戳記
})

test('稽核「動作」可篩選 application.approve 與 application.reject', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const idApprove = await createApp(page, email)
  const idReject = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(idApprove)
  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  await admin.gotoAppDetail(idReject)
  await admin.rejectApp('E2E 測試：退件篩選')
  await expect(page.getByText('已退件', { exact: true })).toBeVisible()

  await admin.gotoAuditLogs()
  await expect(page.locator('#action option[value="application.approve"]')).toBeAttached()
  await expect(page.locator('#action option[value="application.reject"]')).toBeAttached()

  await admin.searchLogs('application.approve', idApprove)
  await expect(page.locator('main ul > li')).toHaveCount(1)
  expect((await admin.getLogItems())[0]).toContain('application.approve')

  await admin.searchLogs('application.reject', idReject)
  await expect(page.locator('main ul > li')).toHaveCount(1)
  expect((await admin.getLogItems())[0]).toContain('application.reject')

  await admin.searchLogs('application.reject', idApprove)
  await expect(page.getByText('沒有符合條件的稽核紀錄。')).toBeVisible()
})

test('稽核「動作」可篩選 ldap.drift', async ({ page, browser, mailpit }) => {
  const staffEmail = newEmail()
  const staffPassword = 'LdapDrift@2026!'
  const { memberId: staffMemberId } = seedLdapEmployee({ email: staffEmail, password: staffPassword, emailVerified: true })
  backdatePasswordChangedAt(staffEmail, 10)

  // 員工登入觸發 pwdChangedTime 鏡像同步，寫入 ldap.drift 稽核紀錄
  const staffCtx = await browser.newContext()
  const staffPage = await staffCtx.newPage()
  try {
    const staffMember = new MemberPage(staffPage)
    await staffMember.gotoLogin()
    await staffMember.fillLoginForm(staffEmail, staffPassword)
    await staffMember.submitLogin()
    await expect(staffPage).toHaveURL(/\/member$/)
  } finally {
    await staffCtx.close()
  }

  await signIn(page, mailpit, true)
  const admin = new AdminPage(page)
  await admin.gotoAuditLogs()

  await expect(page.locator('#action option[value="ldap.drift"]')).toBeAttached()
  await admin.searchLogs('ldap.drift', staffMemberId)
  await expect(page.locator('main ul > li')).toHaveCount(1)
  const items = await admin.getLogItems()
  expect(items[0]).toContain('ldap.drift')
  expect(items[0]).toContain(staffMemberId)

  await admin.searchLogs('member.ldap_create', staffMemberId)
  await expect(page.getByText('沒有符合條件的稽核紀錄。')).toBeVisible()
})

test('稽核紀錄讀取連線失敗時顯示錯誤，不可顯示成沒有稽核紀錄', async ({ page, mailpit }) => {
  await signIn(page, mailpit, true)
  await page.route('**/api/v1/admin/audit-logs*', (route) => route.abort())

  const admin = new AdminPage(page)
  await admin.gotoAuditLogs()

  await expect(page.getByText('載入中...')).toBeHidden()
  await expect(page.getByRole('alert')).toContainText('無法連線，請檢查網路後再試一次')
  await expect(page.getByText('沒有符合條件的稽核紀錄。')).toHaveCount(0)

  await page.unroute('**/api/v1/admin/audit-logs*')
  await admin.searchLogs()
  await expect(page.getByText('載入中...')).toBeHidden()
  await expect(page.getByRole('alert')).toHaveCount(0)
})

test('管理員開著待審專案審核頁時專案被退件重送，按核准顯示內容已更新提示並保留意見，再核准成功', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  // 管理員先開著待審詳情頁並填入審核意見
  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  await page.locator('#reason').fill('先填入的審核意見')

  // 另一分頁先退件，開發者再修改用途重送
  const otherPage = await page.context().newPage()
  try {
    const admin2 = new AdminPage(otherPage)
    await admin2.gotoAppDetail(id)
    await admin2.rejectApp('請補充業務說明')
    await expect(otherPage.getByText('已退件', { exact: true })).toBeVisible()

    const dev2 = new DeveloperPage(otherPage)
    await dev2.gotoAppDetail(id)
    await dev2.resubmitApp('退件後重送的新業務用途')
    await expect(otherPage.getByText('待審核', { exact: true })).toBeVisible()
  } finally {
    await otherPage.close()
  }

  // 舊頁面按核准，應顯示內容已更新提示、更新用途且保留意見
  await admin.clickApprove()
  const staleAlert = page.getByRole('alert').filter({ hasText: '內容已更新' })
  await expect(staleAlert).toBeVisible()
  await expect(page.locator('main')).toContainText('退件後重送的新業務用途')
  await expect(page.locator('#reason')).toHaveValue('先填入的審核意見')

  // 需先確認最新內容，才可再次核准成功
  await staleAlert.getByRole('button', { name: '我已確認最新內容' }).click()
  await admin.clickApprove()
  await expect(staleAlert).toHaveCount(0)
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
})

test('管理員開著待審專案審核頁時已被其他管理員核准，按退件顯示提示並更新為已啟用狀態', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  await page.locator('#reason').fill('來不及送出的退件意見')

  const otherPage = await page.context().newPage()
  try {
    const admin2 = new AdminPage(otherPage)
    await admin2.gotoAppDetail(id)
    await admin2.clickApprove()
    await expect(otherPage.getByText('啟用中', { exact: true })).toBeVisible()
  } finally {
    await otherPage.close()
  }

  await admin.rejectApp('') // #reason 已預填，直接按退件申請
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
  await expect(page.getByRole('alert').filter({ hasText: '只有待審核的申請單可以退件' })).toBeVisible()
  await expect(page.getByRole('button', { name: '核准上線' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '退件申請' })).toHaveCount(0)
  await expect(page.locator('#reason')).toHaveValue('')
})

test('S1：待審頁遇 409 重載為已停用時清空原因；停用頁遇 409 重載仍為已停用時保留原因', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  await page.locator('#reason').fill('這是核准意見')

  // 另一分頁先核准再停用
  const otherPage = await page.context().newPage()
  try {
    const admin2 = new AdminPage(otherPage)
    await admin2.gotoAppDetail(id)
    await admin2.clickApprove()
    await expect(otherPage.getByText('啟用中', { exact: true })).toBeVisible()
    await admin2.suspendApp('另一分頁緊急停用')
    await expect(otherPage.getByText('已停用', { exact: true })).toBeVisible()
  } finally {
    await otherPage.close()
  }

  // 待審頁按核准遇 409 重載為已停用，核准意見應清空
  await admin.clickApprove()
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await expect(page.locator('#reason')).toHaveValue('')

  // 確認最新內容後，在停用頁填入取消停用原因並遇 409 重載仍為已停用，原因應保留
  await page.getByRole('button', { name: '我已確認最新內容' }).click()
  await page.locator('#reason').fill('這是取消停用原因')
  await page.route(`**/api/v1/admin/applications/${id}/status`, (route) =>
    route.fulfill({
      status: 409,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/stale-review-version',
        title: '內容已更新，請重新確認後再審核。',
        status: 409,
      }),
    }),
  )
  await admin.clickUnsuspend()
  await page.unroute(`**/api/v1/admin/applications/${id}/status`)
  await expect(page.getByRole('alert').filter({ hasText: '內容已更新' })).toBeVisible()
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await expect(page.locator('#reason')).toHaveValue('這是取消停用原因')
})

test('S2：409 後重讀遇 403 清空舊資料與審核按鈕；重讀連線失敗保留舊資料', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  const appName = await page.locator('h1').innerText()

  // 先測試重讀連線失敗：保留舊資料
  await page.route(`**/api/v1/admin/applications/${id}/status`, (route) =>
    route.fulfill({
      status: 409,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/stale-review-version',
        title: '內容已更新，請重新確認後再審核。',
        status: 409,
      }),
    }),
  )
  await page.route(`**/api/v1/admin/applications/${id}`, (route) => route.abort())
  await admin.clickApprove()
  await expect(page.getByRole('alert')).toContainText('無法連線，請檢查網路後再試一次')
  await expect(page.locator('h1')).toHaveText(appName)
  await expect(page.getByRole('button', { name: '核准上線' })).toBeVisible()

  await page.unroute(`**/api/v1/admin/applications/${id}`)

  // 再測試重讀遇 403：清空舊資料與審核按鈕
  await page.route(`**/api/v1/admin/applications/${id}`, (route) =>
    route.fulfill({
      status: 403,
      contentType: 'application/problem+json',
      body: JSON.stringify({
        type: 'https://auth.1111.com.tw/errors/forbidden',
        title: '此帳號不是平台管理員',
        status: 403,
      }),
    }),
  )
  await admin.clickApprove()
  await expect(page.getByRole('alert')).toContainText('此帳號不是平台管理員')
  await page.unroute(`**/api/v1/admin/applications/${id}`)
  await page.unroute(`**/api/v1/admin/applications/${id}/status`)
  await expect(page.getByRole('button', { name: '核准上線' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '退件申請' })).toHaveCount(0)
})

test('S3：緊急停用遇 409 應重新載入最新狀態並清空已填停用原因', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)
  setApplicationStatus(id, 0)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  const otherPage = await page.context().newPage()
  try {
    const admin2 = new AdminPage(otherPage)
    await admin2.gotoAppDetail(id)
    await admin2.suspendApp('另一分頁已停用')
    await expect(otherPage.getByText('已停用', { exact: true })).toBeVisible()
  } finally {
    await otherPage.close()
  }

  await admin.suspendApp('來不及送出的停用原因')
  await expect(page.getByText('已停用', { exact: true })).toBeVisible()
  await expect(page.getByRole('alert').filter({ hasText: 'Suspended' })).toBeVisible()
  await expect(page.getByRole('button', { name: '停用應用程式（緊急斷路）' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: '取消停用' })).toBeVisible()
  await expect(page.locator('#reason')).toHaveValue('')
})

test('D1：stale-review-version 後以真實滑鼠在原位置連點兩下不會核准，確認後才可核准', async ({ page, mailpit }) => {
  const { email } = await signIn(page, mailpit, true)
  const id = await createApp(page, email)

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()

  const otherPage = await page.context().newPage()
  try {
    const admin2 = new AdminPage(otherPage)
    await admin2.gotoAppDetail(id)
    await admin2.rejectApp('請補充說明')
    await expect(otherPage.getByText('已退件', { exact: true })).toBeVisible()

    const dev2 = new DeveloperPage(otherPage)
    await dev2.gotoAppDetail(id)
    await dev2.resubmitApp('連點防護測試新用途')
    await expect(otherPage.getByText('待審核', { exact: true })).toBeVisible()
  } finally {
    await otherPage.close()
  }

  const approveBtn = page.getByRole('button', { name: '核准上線' })
  await approveBtn.scrollIntoViewIfNeeded()
  const approveBox = await approveBtn.boundingBox()
  expect(approveBox).not.toBeNull()
  const clickX = approveBox!.x + approveBox!.width / 2
  const clickY = approveBox!.y + approveBox!.height / 2

  // 第一下以真實滑鼠點擊核准按鈕位置，觸發 409 與重新載入
  await page.mouse.click(clickX, clickY)
  const staleAlert = page.getByRole('alert').filter({ hasText: '內容已更新' })
  await expect(staleAlert).toBeVisible()
  await expect(approveBtn).toBeDisabled()

  // 第二下在原位置以真實滑鼠點擊，不可誤觸發核准或確認按鈕
  const confirmBtn = staleAlert.getByRole('button', { name: '我已確認最新內容' })
  const confirmBox = await confirmBtn.boundingBox()
  expect(confirmBox).not.toBeNull()
  expect(confirmBox!.y + confirmBox!.height).toBeLessThan(approveBox!.y)

  await page.mouse.click(clickX, clickY)
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()
  await expect(approveBtn).toBeDisabled()

  // 點擊上方提示區內的確認按鈕後，才恢復可核准並核准成功
  await confirmBtn.click()
  await expect(approveBtn).toBeEnabled()
  await approveBtn.click()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
})
