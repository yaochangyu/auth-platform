import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { newEmail, registerAndActivate, login, seedAdmin } from '../support/member-flow'
import { promoteToAdmin } from '../support/db-helper'

async function signInAsAdminAndDeveloper(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)
  return email
}

test('開發者逐欄申請會員資料欄位，管理員檢視欄位明細並核准上線', async ({ page, mailpit }) => {
  const email = await signInAsAdminAndDeveloper(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: `E2E 欄位申請 ${Date.now()}`, description: '測試逐欄申請', contactEmail: email })

  // 逐欄勾選申請欄位：暱稱（必要）與 Email（選填）
  const fieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await expect(fieldSection).toBeVisible()

  await fieldSection.getByRole('checkbox', { name: '暱稱', exact: true }).check()
  await fieldSection.getByLabel('暱稱 設為必要欄位').check()
  await fieldSection.getByLabel('暱稱 使用目的').fill('顯示您的公開暱稱')

  await fieldSection.getByRole('checkbox', { name: 'Email', exact: true }).check()
  await fieldSection.getByLabel('Email 使用目的').fill('寄送系統通知信')

  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  const id = page.url().split('/').pop()!

  // 管理員檢視詳情應看到申請的欄位、必要/選填標記與使用目的
  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  const adminFieldSection = page.getByRole('region', { name: '申請的會員資料欄位' })
  await expect(adminFieldSection).toContainText('暱稱')
  await expect(adminFieldSection).toContainText('必要')
  await expect(adminFieldSection).toContainText('顯示您的公開暱稱')
  await expect(adminFieldSection).toContainText('Email')
  await expect(adminFieldSection).toContainText('選填')
  await expect(adminFieldSection).toContainText('寄送系統通知信')

  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  // 開發者後台應顯示生效中的欄位設定（實際勾選狀態、必要設定與使用目的）
  await dev.gotoAppDetail(id)
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
  const devFieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await expect(devFieldSection.getByRole('checkbox', { name: '暱稱', exact: true })).toBeChecked()
  await expect(devFieldSection.getByRole('checkbox', { name: 'Email', exact: true })).toBeChecked()
  await expect(devFieldSection.getByRole('checkbox', { name: '生日', exact: true })).not.toBeChecked()
  await expect(devFieldSection.getByLabel('暱稱 設為必要欄位')).toBeChecked()
  await expect(devFieldSection.getByLabel('Email 設為必要欄位')).not.toBeChecked()
  await expect(devFieldSection.getByLabel('暱稱 使用目的')).toHaveValue('顯示您的公開暱稱')
  await expect(devFieldSection.getByLabel('Email 使用目的')).toHaveValue('寄送系統通知信')
})

test('已上線應用縮減欄位立即生效，擴張變更進入待審並可退件與核准', async ({ page, mailpit }) => {
  const email = await signInAsAdminAndDeveloper(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: `E2E 欄位變更 ${Date.now()}`, description: '測試上線後欄位變更', contactEmail: email })

  const fieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await expect(fieldSection).toBeVisible()
  await fieldSection.getByRole('checkbox', { name: '暱稱', exact: true }).check()
  await fieldSection.getByLabel('暱稱 設為必要欄位').check()
  await fieldSection.getByLabel('暱稱 使用目的').fill('顯示公開暱稱')
  await fieldSection.getByRole('checkbox', { name: 'Email', exact: true }).check()
  await fieldSection.getByLabel('Email 使用目的').fill('寄送活動通知')

  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  const id = page.url().split('/').pop()!

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  // 1. 縮減變更（移除 Email）應立即生效且不需重審
  await dev.gotoAppDetail(id)
  const devFieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await expect(devFieldSection).toBeVisible()
  await devFieldSection.getByRole('checkbox', { name: 'Email', exact: true }).uncheck()
  await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
  await expect(page.getByText('已更新欄位設定。')).toBeVisible()
  await page.reload()
  await expect(devFieldSection).toBeVisible()
  await expect(devFieldSection.getByRole('checkbox', { name: 'Email', exact: true })).not.toBeChecked()
  await expect(page.getByText('欄位變更待審核')).toHaveCount(0)

  // 2. 擴張變更（新增手機號碼）應進入待審變更，原生效設定維持不變
  await devFieldSection.getByRole('checkbox', { name: '手機號碼', exact: true }).check()
  await devFieldSection.getByLabel('手機號碼 使用目的').fill('簡訊通知')
  await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
  await expect(page.getByText('欄位變更待審核')).toBeVisible()

  // 管理員可從列表頁篩選「待審欄位變更」進入審核並先退件欄位變更（應顯示變更前後對比）
  await admin.gotoApplications()
  await page.locator('#fieldChangeStatusFilter').selectOption('PendingReview')
  const pendingRow = page.locator(`a[href="/applications/${id}"]`)
  await expect(pendingRow).toBeVisible()
  await expect(pendingRow).toContainText('待審欄位變更')
  await pendingRow.click()
  const changeSection = page.getByRole('region', { name: '待審欄位變更' })
  await expect(changeSection).toBeVisible()
  await expect(changeSection).toContainText('變更前')
  await expect(changeSection).toContainText('暱稱')
  await expect(changeSection).toContainText('變更後')
  await expect(changeSection).toContainText('手機號碼')
  await expect(changeSection).toContainText('簡訊通知')
  await changeSection.locator('#fieldChangeReason').fill('手機號碼用途說明不夠明確')
  await changeSection.getByRole('button', { name: '退件欄位變更' }).click()
  await expect(page.getByText('已退件欄位變更')).toBeVisible()

  // 開發者看到退件原因並修正後重送，管理員核准
  await dev.gotoAppDetail(id)
  await expect(page.getByText('手機號碼用途說明不夠明確')).toBeVisible()
  await devFieldSection.getByRole('checkbox', { name: '手機號碼', exact: true }).check()
  await devFieldSection.getByLabel('手機號碼 使用目的').fill('交易安全簡訊驗證')
  await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
  await expect(page.getByText('欄位變更待審核')).toBeVisible()

  await admin.gotoAppDetail(id)
  await expect(changeSection).toBeVisible()
  await changeSection.getByRole('button', { name: '核准欄位變更' }).click()
  await expect(changeSection).toHaveCount(0)
  const adminFieldSection = page.getByRole('region', { name: '申請的會員資料欄位' })
  await expect(adminFieldSection).toContainText('手機號碼')
  await expect(adminFieldSection).toContainText('交易安全簡訊驗證')

  // 稽核紀錄應包含退件與核准紀錄
  await admin.gotoAuditLogs({ targetId: id })
  await expect(page.locator('main ul > li').first()).toBeVisible()
  const logs = (await admin.getLogItems()).join('\n')
  expect(logs).toContain('application.field_change_reject')
  expect(logs).toContain('application.field_change_approve')
})

test('管理員開著欄位變更審核頁時開發者重送，按核准顯示內容已更新提示並重新載入後核准成功', async ({ page, mailpit }) => {
  const email = await signInAsAdminAndDeveloper(page, mailpit)
  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: `E2E 過時版本審核 ${Date.now()}`, description: '測試過時版本重載', contactEmail: email })

  const fieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await expect(fieldSection).toBeVisible()
  await fieldSection.getByRole('checkbox', { name: '暱稱', exact: true }).check()
  await fieldSection.getByLabel('暱稱 設為必要欄位').check()
  await fieldSection.getByLabel('暱稱 使用目的').fill('顯示公開暱稱')

  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  const id = page.url().split('/').pop()!

  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await expect(page.getByRole('heading', { name: '審核與緊急斷路' })).toBeVisible()
  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()

  // 開發者送出欄位變更申請
  await dev.gotoAppDetail(id)
  const devFieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await expect(devFieldSection).toBeVisible()
  await devFieldSection.getByRole('checkbox', { name: '手機號碼', exact: true }).check()
  await devFieldSection.getByLabel('手機號碼 使用目的').fill('初版簡訊通知')
  await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
  await expect(page.getByText('欄位變更待審核')).toBeVisible()

  // 管理員開著審核頁，看到初版待審內容
  await admin.gotoAppDetail(id)
  const changeSection = page.getByRole('region', { name: '待審欄位變更' })
  await expect(changeSection).toBeVisible()
  await expect(changeSection).toContainText('初版簡訊通知')

  // 開發者在另一個分頁重送新的欄位變更內容
  const devPage = await page.context().newPage()
  try {
    const dev2 = new DeveloperPage(devPage)
    await dev2.gotoAppDetail(id)
    const dev2FieldSection = devPage.getByRole('region', { name: '會員資料欄位授權' })
    await expect(dev2FieldSection).toBeVisible()
    await dev2FieldSection.getByLabel('手機號碼 使用目的').fill('交易安全與登入異常簡訊通知')
    await dev2FieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
    await expect(devPage.getByText('欄位變更待審核')).toBeVisible()
  } finally {
    await devPage.close()
  }

  // 管理員在舊畫面上按核准，應顯示內容已更新提示並保留已填意見，同時重新載入最新待審內容
  await changeSection.locator('#fieldChangeReason').fill('先填入的欄位審核意見')
  await changeSection.getByRole('button', { name: '核准欄位變更' }).click()
  const staleAlert = page.getByRole('alert').filter({ hasText: '內容已更新' })
  await expect(staleAlert).toBeVisible()
  await expect(changeSection).toContainText('交易安全與登入異常簡訊通知')
  await expect(changeSection.locator('#fieldChangeReason')).toHaveValue('先填入的欄位審核意見')

  // 管理員確認最新內容後再次核准成功，過時提示消失；期間緊急停用按鈕仍可按
  await expect(changeSection.getByRole('button', { name: '核准欄位變更' })).toBeDisabled()
  await expect(page.getByRole('button', { name: '停用應用程式（緊急斷路）' })).toBeEnabled()
  await staleAlert.getByRole('button', { name: '我已確認最新內容' }).click()
  await expect(changeSection.getByRole('button', { name: '核准欄位變更' })).toBeEnabled()
  await changeSection.getByRole('button', { name: '核准欄位變更' }).click()
  await expect(staleAlert).toHaveCount(0)
  await expect(changeSection).toHaveCount(0)
  const adminFieldSection = page.getByRole('region', { name: '申請的會員資料欄位' })
  await expect(adminFieldSection).toContainText('手機號碼')
  await expect(adminFieldSection).toContainText('交易安全與登入異常簡訊通知')
})
