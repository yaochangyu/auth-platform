import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { AdminPage } from '../pages/admin-page'
import { newEmail, registerAndActivate, login, enableEmailOtp } from '../support/member-flow'
import { promoteToAdmin } from '../support/db-helper'
import { seedLdapEmployee } from '../support/ldap-helper'

test('LDAP 來源的管理員不顯示「升為超級管理員」按鈕，仍可撤銷（#165）', async ({ page, mailpit }) => {
  const ldapEmail = newEmail()
  seedLdapEmployee({ email: ldapEmail, password: 'Ldap!Passw0rd#165', emailVerified: true })
  promoteToAdmin(ldapEmail, 'admin')

  const member = new MemberPage(page)
  const dbEmail = newEmail()
  await registerAndActivate(member, mailpit, dbEmail)
  promoteToAdmin(dbEmail, 'admin')

  const superEmail = newEmail()
  await registerAndActivate(member, mailpit, superEmail)
  promoteToAdmin(superEmail, 'super_admin')
  await login(member, superEmail)
  await enableEmailOtp(member, mailpit, superEmail)

  const admin = new AdminPage(page)
  await admin.gotoAdministrators()

  // 先等兩列都載入，並以資料庫來源的管理員作對照，避免「不顯示」假綠
  const dbRow = admin.administratorRow(dbEmail)
  await expect(dbRow.getByRole('button', { name: '升為超級管理員' })).toBeVisible()
  const ldapRow = admin.administratorRow(ldapEmail)
  await expect(ldapRow.getByRole('button', { name: '撤銷' })).toBeVisible()
  await expect(ldapRow.getByRole('button', { name: '升為超級管理員' })).toHaveCount(0)
})
