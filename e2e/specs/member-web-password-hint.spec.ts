import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { clearPasswordHash } from '../support/db-helper'
import { newEmail, registerAndActivate, login } from '../support/member-flow'

const NEW_PASSWORD = 'NewPassw0rd!E2e#2'

test('無密碼會員在「變更 Email」頁操作前看到「請先設定密碼」提示，並可點擊連結完成設定密碼', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  clearPasswordHash(email)

  await member.gotoAccountEdit()

  // 操作前即應顯示提示與前往設定密碼的連結
  await expect(page.getByText(/請先設定密碼/)).toBeVisible()
  const link = page.getByRole('link', { name: /前往設定密碼/ })
  await expect(link).toBeVisible()

  await link.click()
  await expect(page).toHaveURL(/\/social-identities$/)

  await page.getByRole('button', { name: '寄送驗證碼到我的 Email' }).click()
  const code = await mailpit.waitForCode(email, '設定密碼驗證碼')
  await page.locator('#set-code').fill(code)
  await page.locator('#set-new').fill(NEW_PASSWORD)
  await page.locator('#set-confirm').fill(NEW_PASSWORD)
  await page.getByRole('button', { name: '設定密碼' }).click()
  await expect(page.getByText('密碼已設定。')).toBeVisible()

  // 設定密碼完成後回到變更 Email 頁，提示應消失
  await member.gotoAccountEdit()
  await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByText(/請先設定密碼/)).toBeHidden()
  await expect(page.getByRole('link', { name: /前往設定密碼/ })).toBeHidden()
})

test('無密碼會員在「二階段驗證」頁操作前看到「請先設定密碼」提示與前往設定密碼的連結', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  clearPasswordHash(email)

  await member.gotoTwoFactor()

  // 操作前即應顯示提示與前往設定密碼的連結
  await expect(page.getByText(/請先設定密碼/)).toBeVisible()
  const link = page.getByRole('link', { name: /前往設定密碼/ })
  await expect(link).toBeVisible()

  await link.click()
  await expect(page).toHaveURL(/\/social-identities$/)
  await expect(page.getByRole('button', { name: '寄送驗證碼到我的 Email' })).toBeVisible()
})

test('無密碼會員在「修改密碼」區塊操作前看到「請先設定密碼」提示與前往設定密碼的連結', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  clearPasswordHash(email)

  await member.gotoProfile()

  // 未送出表單前即應顯示提示與前往設定密碼的連結
  await expect(page.getByText(/請先設定密碼/)).toBeVisible()
  const link = page.getByRole('link', { name: /前往設定密碼/ })
  await expect(link).toBeVisible()

  await link.click()
  await expect(page).toHaveURL(/\/social-identities$/)
})

test('無密碼會員在「裝置管理」頁操作前看到「請先設定密碼」提示與前往設定密碼的連結', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  clearPasswordHash(email)

  await member.gotoDevices()

  await expect(page.getByText(/請先設定密碼/)).toBeVisible()
  const link = page.getByRole('link', { name: /前往設定密碼/ })
  await expect(link).toBeVisible()

  await link.click()
  await expect(page).toHaveURL(/\/social-identities$/)
})

test('已有密碼的會員在「變更 Email」、「二階段驗證」、「修改密碼」與「裝置管理」頁不顯示「請先設定密碼」提示', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await member.gotoAccountEdit()
  await expect(page.getByRole('heading', { name: '變更登入 Email' })).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByText(/請先設定密碼/)).toBeHidden()
  await expect(page.getByRole('link', { name: /前往設定密碼/ })).toBeHidden()

  await member.gotoTwoFactor()
  await expect(page.getByLabel('目前密碼')).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByText(/請先設定密碼/)).toBeHidden()
  await expect(page.getByRole('link', { name: /前往設定密碼/ })).toBeHidden()

  await member.gotoProfile()
  await expect(page.getByRole('heading', { name: '修改密碼' })).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByText(/請先設定密碼/)).toBeHidden()
  await expect(page.getByRole('link', { name: /前往設定密碼/ })).toBeHidden()

  await member.gotoDevices()
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByText(/請先設定密碼/)).toBeHidden()
  await expect(page.getByRole('link', { name: /前往設定密碼/ })).toBeHidden()
})
