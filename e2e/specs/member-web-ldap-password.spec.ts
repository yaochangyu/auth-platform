import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { PASSWORD, newEmail, registerAndActivate, login } from '../support/member-flow'
import { backdatePasswordChangedAt } from '../support/db-helper'
import {
  seedLdapEmployee,
  backdateLdapEmployeePassword,
  isEmailVerifiedInDb,
} from '../support/ldap-helper'

const TEMP_PASSWORD = 'Temp@Ldap2026!'
const NEW_PASSWORD_1 = 'LdapNew@2026!1'
const NEW_PASSWORD_2 = 'LdapNew@2026!2'

test('登入頁固定顯示員工超過 180 天未變更密碼的忘記密碼提示，且可點擊前往忘記密碼頁', async ({ page }) => {
  const member = new MemberPage(page)
  await member.gotoLogin()
  await expect(page.getByRole('button', { name: '登入' })).toBeVisible()

  // 提示為純文字，不與下方「忘記密碼？」連結重複
  await expect(page.getByText('員工超過 180 天未變更密碼者，請使用『忘記密碼』')).toBeVisible()
  await page.getByRole('link', { name: /忘記密碼/ }).click()
  await expect(page).toHaveURL(/\/forgot-password$/)
})

test('首次登入或重設後（pwdReset=TRUE）的員工須提供目前密碼（臨時密碼）才能設定新密碼並登入', async ({ page }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  seedLdapEmployee({ email, password: TEMP_PASSWORD, pwdReset: true, emailVerified: true })

  await member.gotoLogin()
  await member.fillLoginForm(email, TEMP_PASSWORD)
  await member.submitLogin()

  await expect(page).toHaveURL(/\/password-expired$/)
  await expect(page.getByRole('heading', { name: '請設定新密碼' })).toBeVisible()

  // 必須有「目前密碼」欄位供員工輸入臨時密碼
  const currentInput = page.getByLabel('目前密碼')
  await expect(currentInput).toBeVisible()

  // 1) 目前密碼錯誤應被拒絕
  await currentInput.fill('Wrong@Temp2026!')
  await page.locator('#expired-new').fill(NEW_PASSWORD_1)
  await page.locator('#expired-confirm').fill(NEW_PASSWORD_1)
  await page.getByRole('button', { name: '變更密碼並登入' }).click()
  await expect(page.getByRole('alert')).toContainText('目前密碼不正確')

  // 2) 沿用目前密碼應被 LDAP 拒絕
  await currentInput.fill(TEMP_PASSWORD)
  await page.locator('#expired-new').fill(TEMP_PASSWORD)
  await page.locator('#expired-confirm').fill(TEMP_PASSWORD)
  await page.getByRole('button', { name: '變更密碼並登入' }).click()
  await expect(page.getByText('不可與目前或最近 3 次用過的密碼相同')).toBeVisible()

  // 3) 輸入正確臨時密碼與合規新密碼後成功登入並進入會員中心
  await currentInput.fill(TEMP_PASSWORD)
  await page.locator('#expired-new').fill(NEW_PASSWORD_1)
  await page.locator('#expired-confirm').fill(NEW_PASSWORD_1)
  await page.getByRole('button', { name: '變更密碼並登入' }).click()

  await expect(page).toHaveURL(/\/member$/)
  await member.clickLogout()
  await expect(page).toHaveURL(/\/login/)

  // 4) 以新密碼可正常登入
  await member.fillLoginForm(email, NEW_PASSWORD_1)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
})

test('密碼距離到期前 14 天內的員工登入時看到到期提醒，點選立即變更後可主動修改密碼', async ({ page }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  seedLdapEmployee({ email, password: NEW_PASSWORD_1, backdateDays: 170, emailVerified: true })

  await member.gotoLogin()
  await member.fillLoginForm(email, NEW_PASSWORD_1)
  await member.submitLogin()

  await expect(page.getByRole('alert')).toContainText('到期後須變更才能登入')
  await page.getByRole('button', { name: '立即變更' }).click()

  await expect(page).toHaveURL(/\/password-expired/)
  await expect(page.getByRole('heading', { name: '變更密碼' })).toBeVisible()
  await page.getByLabel('目前密碼').fill(NEW_PASSWORD_1)
  await page.locator('#newPassword').fill(NEW_PASSWORD_2)
  await page.locator('#confirmPassword').fill(NEW_PASSWORD_2)
  await page.getByRole('button', { name: '更新密碼' }).click()

  await expect(page).toHaveURL(/\/member$/)
  await member.clickLogout()
  await expect(page).toHaveURL(/\/login/)

  await member.fillLoginForm(email, NEW_PASSWORD_2)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
})

test('既有 Session 密碼已到期（>180 天）的 LDAP 員工進入 /password-expired 改為寄送重設信，不顯示改密碼表單', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  const { memberId } = seedLdapEmployee({ email, password: NEW_PASSWORD_1, emailVerified: true })

  await member.gotoLogin()
  await member.fillLoginForm(email, NEW_PASSWORD_1)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)

  // 模擬登入後密碼超過 180 天到期
  backdateLdapEmployeePassword(email, memberId, 181)

  await page.goto('http://member.1111.com.tw:8080/password-expired')
  await expect(page.getByRole('heading', { name: '密碼已到期' })).toBeVisible()
  await page.waitForLoadState('networkidle')

  // LDAP 到期帳號不應顯示一般改密碼表單，應改顯示「寄送重設信」按鈕
  await expect(page.getByLabel('目前密碼')).toBeHidden()
  const sendBtn = page.getByRole('button', { name: '寄送重設信' })
  await expect(sendBtn).toBeVisible()

  await sendBtn.click()
  const token = await mailpit.waitForToken(email, '重設您的密碼')
  await page.goto(`http://member.1111.com.tw:8080/reset-password?token=${encodeURIComponent(token)}`)
  await page.locator('#newPassword').fill(NEW_PASSWORD_2)
  await page.locator('#confirmPassword').fill(NEW_PASSWORD_2)
  await page.getByRole('button', { name: '重設密碼' }).click()
  await expect(page.getByRole('link', { name: '前往登入' })).toBeVisible()

  await member.gotoLogin()
  await member.fillLoginForm(email, NEW_PASSWORD_2)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
})

test('未驗證 Email 的到期員工可自助重設密碼並視為已驗證；未到期員工申請忘記密碼回應相同', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const expiredEmail = newEmail()
  const activeEmail = newEmail()
  const unknownEmail = newEmail()

  seedLdapEmployee({ email: expiredEmail, password: NEW_PASSWORD_1, backdateDays: 181, emailVerified: false })
  seedLdapEmployee({ email: activeEmail, password: NEW_PASSWORD_1, backdateDays: 10, emailVerified: true })

  // 1) 未到期員工與未註冊信箱在忘記密碼頁看到相同回應（防探測）
  await page.goto('http://member.1111.com.tw:8080/forgot-password')
  await page.locator('#email').fill(unknownEmail)
  await page.getByRole('button', { name: '寄送重設密碼信件' }).click()
  const unknownMsg = await page.locator('main p').last().innerText()

  await page.goto('http://member.1111.com.tw:8080/forgot-password')
  await page.locator('#email').fill(activeEmail)
  await page.getByRole('button', { name: '寄送重設密碼信件' }).click()
  await expect(page.locator('main p').last()).toHaveText(unknownMsg)

  // 2) 未驗證 Email 的到期員工申請忘記密碼並完成重設
  await page.goto('http://member.1111.com.tw:8080/forgot-password')
  await page.locator('#email').fill(expiredEmail)
  await page.getByRole('button', { name: '寄送重設密碼信件' }).click()
  await expect(page.locator('main p').last()).toHaveText(unknownMsg)

  const token = await mailpit.waitForToken(expiredEmail, '重設您的密碼')
  await page.goto(`http://member.1111.com.tw:8080/reset-password?token=${encodeURIComponent(token)}`)
  await page.locator('#newPassword').fill(NEW_PASSWORD_2)
  await page.locator('#confirmPassword').fill(NEW_PASSWORD_2)
  await page.getByRole('button', { name: '重設密碼' }).click()
  await expect(page.getByRole('link', { name: '前往登入' })).toBeVisible()

  // 重設成功後 Email 視為已驗證，且可用新密碼登入
  expect(isEmailVerifiedInDb(expiredEmail)).toBe(true)
  await member.gotoLogin()
  await member.fillLoginForm(expiredEmail, NEW_PASSWORD_2)
  await member.submitLogin()
  await expect(page).toHaveURL(/\/member$/)
})

test('一般資料庫會員密碼已到期時登入強制變更不顯示「目前密碼」欄位，變更後可進入會員中心（回歸保護）', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  backdatePasswordChangedAt(email, 181)

  await member.gotoLogin()
  await member.fillLoginForm(email, PASSWORD)
  await member.submitLogin()

  await expect(page).toHaveURL(/\/password-expired$/)
  await expect(page.getByRole('heading', { name: '密碼已到期' })).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByLabel('目前密碼')).toBeHidden()

  await page.locator('#expired-new').fill(NEW_PASSWORD_1)
  await page.locator('#expired-confirm').fill(NEW_PASSWORD_1)
  await page.getByRole('button', { name: '變更密碼並登入' }).click()
  await expect(page).toHaveURL(/\/member$/)
})

test('一般資料庫會員登入後密碼才到期，進入 /password-expired 仍顯示改密碼表單而非「寄送重設信」（回歸保護）', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  backdatePasswordChangedAt(email, 181)

  await page.goto('http://member.1111.com.tw:8080/password-expired')
  await expect(page.getByRole('heading', { name: '密碼已到期' })).toBeVisible()
  await page.waitForLoadState('networkidle')
  await expect(page.getByRole('button', { name: '寄送重設信' })).toBeHidden()
  await expect(page.getByLabel('目前密碼')).toBeVisible()

  await page.getByLabel('目前密碼').fill(PASSWORD)
  await page.locator('#newPassword').fill(NEW_PASSWORD_1)
  await page.locator('#confirmPassword').fill(NEW_PASSWORD_1)
  await page.getByRole('button', { name: '更新密碼' }).click()
  await expect(page).toHaveURL(/\/member$/)
})
