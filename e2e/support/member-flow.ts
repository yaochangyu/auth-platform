import { randomUUID } from 'node:crypto'
import { expect } from '@playwright/test'
import type { MemberPage } from '../pages/member-page'
import type { MailpitClient } from './mailpit-client'
import { promoteToAdmin } from './db-helper'

export const PASSWORD = 'Passw0rd!E2e#1'
export const newEmail = () => `e2e-${randomUUID()}@1111.com.tw`
export const newPhone = () => `09${Math.floor(Math.random() * 1e8).toString().padStart(8, '0')}`

/** 註冊並以信件 Token 完成設定密碼啟用 */
export async function registerAndActivate(member: MemberPage, mailpit: MailpitClient, email: string, phoneNumber?: string) {
  await member.gotoRegister()
  await member.fillRegisterForm(email)
  await member.submitRegister()
  await expect(member.page.getByText('請到信箱收信，依信中說明完成下一步。')).toBeVisible()
  const token = await mailpit.waitForToken(email, '請驗證您的會員信箱')
  await member.gotoCompleteRegister(token)
  await member.fillCompleteRegisterForm({ displayName: 'E2E 測試員', password: PASSWORD, phoneNumber })
  await member.submitCompleteRegister()
  await expect(member.page.getByText('會員狀態：Active')).toBeVisible()
}

/** 沒有任何超級管理員時 admin-web 會改導向 /setup（#107、#123），需要管理後台正常運作的測試先建立一位（不登入），避免相依執行順序 */
export async function seedAdmin(member: MemberPage, mailpit: MailpitClient) {
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email, 'super_admin')
}

export async function login(member: MemberPage, account: string) {
  await member.gotoLogin()
  await member.fillLoginForm(account, PASSWORD)
  await member.submitLogin()
  await member.page.waitForURL('**/member')
}

export async function enableEmailOtp(member: MemberPage, mailpit: MailpitClient, email: string) {
  await member.gotoTwoFactor()
  await expect(member.page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()
  await member.page.locator('#password').fill(PASSWORD)
  await member.page.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
  const code = await mailpit.waitForCode(email)
  await member.page.locator('#enableEmailCode').fill(code)
  await member.page.getByRole('button', { name: '綁定', exact: true }).click()
  await expect(member.page.locator('section', { hasText: '請立即抄下復原碼' })).toBeVisible()
}

