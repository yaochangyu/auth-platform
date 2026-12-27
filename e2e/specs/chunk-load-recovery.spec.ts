import type { Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import type { MailpitClient } from '../support/mailpit-client'
import { AdminPage } from '../pages/admin-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'

type InterceptMode = 'fail-once' | 'always-fail'

/** 攔截符合樣式的頁面程式檔（含雜湊檔名），回傳讀取請求次數的函式 */
async function interceptChunk(page: Page, pattern: string, mode: InterceptMode) {
  let requests = 0
  await page.route(pattern, async (route) => {
    requests += 1
    if (mode === 'always-fail' || requests === 1) {
      await route.abort('failed')
      return
    }
    await route.continue()
  })
  return () => requests
}

/** 持續失敗時：等待錯誤訊息與重試按鈕出現，確認未無限重載且未停留在「登入中...」 */
async function expectContinuousFailureUI(page: Page, getRequests: () => number) {
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(page.getByRole('button', { name: /重試|重新載入|重新整理|再試一次/ })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
  expect(getRequests()).toBeGreaterThanOrEqual(2)
  expect(getRequests()).toBeLessThanOrEqual(5)
}

async function signInAsAdmin(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit)
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email)
  await login(member, email)
}

async function signInDeveloperToApps(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const dev = new DeveloperPage(page)
  await dev.gotoApps()
  await expect(page.getByRole('heading', { name: '我的應用程式' })).toBeVisible()
}

async function signInMemberToProfile(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  await expect(page.getByRole('heading', { name: '會員中心' })).toBeVisible()
}

test('admin-web：登入回呼後切換至會員頁，程式檔失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const getRequests = await interceptChunk(page, '**/assets/MembersView-*.js', 'fail-once')

  await new AdminPage(page).gotoMembers()

  await expect(page).toHaveURL(/\/members$/)
  await expect(page.getByRole('heading', { name: '會員', exact: true })).toBeVisible()
  await expect(page.getByText('登入中...')).toHaveCount(0)
  expect(getRequests()).toBe(2)
})

test('admin-web：登入回呼後切換至會員頁，程式檔持續失敗時停止重載並顯示錯誤與重試', async ({ page, mailpit }) => {
  await signInAsAdmin(page, mailpit)
  const getRequests = await interceptChunk(page, '**/assets/MembersView-*.js', 'always-fail')

  await new AdminPage(page).gotoMembers()

  await expectContinuousFailureUI(page, getRequests)
})

test('developer-web：切換至申請新應用頁，程式檔失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const getRequests = await interceptChunk(page, '**/assets/ApplicationCreateView-*.js', 'fail-once')

  await page.getByRole('link', { name: '申請新應用' }).click()

  await expect(page).toHaveURL(/\/apps\/new$/)
  await expect(page.getByRole('heading', { name: '申請新應用程式' })).toBeVisible()
  expect(getRequests()).toBe(2)
})

test('developer-web：切換至申請新應用頁，程式檔持續失敗時停止重載並顯示錯誤與重試', async ({ page, mailpit }) => {
  await signInDeveloperToApps(page, mailpit)
  const getRequests = await interceptChunk(page, '**/assets/ApplicationCreateView-*.js', 'always-fail')

  await page.getByRole('link', { name: '申請新應用' }).click()

  await expectContinuousFailureUI(page, getRequests)
})

test('member-web：切換至登入中的裝置頁，程式檔失敗一次後自動重載恢復', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const getRequests = await interceptChunk(page, '**/assets/DevicesView-*.js', 'fail-once')

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()

  await expect(page).toHaveURL(/\/devices$/)
  await expect(page.getByRole('heading', { name: '登入中的裝置' })).toBeVisible()
  expect(getRequests()).toBe(2)
})

test('member-web：切換至登入中的裝置頁，程式檔持續失敗時停止重載並顯示錯誤與重試', async ({ page, mailpit }) => {
  await signInMemberToProfile(page, mailpit)
  const getRequests = await interceptChunk(page, '**/assets/DevicesView-*.js', 'always-fail')

  await page.getByRole('link', { name: /管理登入中的裝置/ }).click()

  await expectContinuousFailureUI(page, getRequests)
})
