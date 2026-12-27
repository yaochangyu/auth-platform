import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin, seedFailedEmail } from '../support/db-helper'

async function signInAsAdmin(page: Page, mailpit: MailpitClient) {
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)
}

// #172：寄送失敗清單
test('管理員從導覽列查看寄送失敗清單，不含信件內文、錯誤訊息與重寄按鈕', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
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
  await expect(retryingRow).toContainText('嘗試 2 / 20 次')
  await expect(retryingRow).toContainText(/建立 \d[^・]*・最後嘗試 \d/)
  const exhaustedRow = page.locator('main ul > li', { hasText: exhausted })
  await expect(exhaustedRow).toContainText('E2E 已放棄主旨')
  await expect(exhaustedRow).toContainText('已放棄')
  await expect(exhaustedRow).toContainText('嘗試 5 / 5 次')
  await expect(exhaustedRow).toContainText(/建立 \d[^・]*・最後嘗試 \d/)

  // 兩列都載入後才斷言「不顯示」
  await expect(page.locator('main')).not.toContainText('e2e-body-secret')
  await expect(page.locator('main')).not.toContainText('e2e-smtp-secret')
  await expect(page.locator('main').getByRole('button', { name: /重寄|重送/ })).toHaveCount(0)
})

test('清單讀取連線失敗時顯示錯誤，不可顯示成沒有失敗信件', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  await page.route('**/api/v1/admin/failed-emails*', (route) => route.abort())

  await new AdminPage(page).gotoApplications()
  await page.locator('header nav').getByRole('link', { name: '寄送失敗' }).click()

  await expect(page.getByRole('alert')).toContainText('無法連線，請檢查網路後再試一次')
  await expect(page.getByText('沒有寄送失敗的信件')).toHaveCount(0)
})
