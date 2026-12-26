import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin, seedFailedEmail } from '../support/db-helper'

// #172：寄送失敗清單
test('管理員從導覽列查看寄送失敗清單，不含信件內文、錯誤訊息與重寄按鈕', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)

  const retrying = newEmail()
  const exhausted = newEmail()
  seedFailedEmail(retrying, 'E2E 重試中主旨', 'retrying')
  seedFailedEmail(exhausted, 'E2E 已放棄主旨', 'exhausted')

  await new AdminPage(page).gotoApplications()
  await page.locator('header nav').getByRole('link', { name: '寄送失敗' }).click()
  await expect(page).toHaveURL(/\/failed-emails$/)
  await expect(page.getByRole('heading', { name: '寄送失敗的信件' })).toBeVisible()

  const retryingRow = page.locator('main ul > li', { hasText: retrying })
  await expect(retryingRow).toContainText('E2E 重試中主旨')
  await expect(retryingRow).toContainText('重試中')
  const exhaustedRow = page.locator('main ul > li', { hasText: exhausted })
  await expect(exhaustedRow).toContainText('E2E 已放棄主旨')
  await expect(exhaustedRow).toContainText('已放棄')

  // 兩列都載入後才斷言「不顯示」
  await expect(page.locator('main')).not.toContainText('e2e-body-secret')
  await expect(page.locator('main')).not.toContainText('e2e-smtp-secret')
  await expect(page.locator('main').getByRole('button', { name: /重寄|重送/ })).toHaveCount(0)
})
