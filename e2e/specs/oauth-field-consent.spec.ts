import crypto from 'node:crypto'
import http from 'node:http'
import type { Browser, Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { promoteToAdmin, seedApprovedFieldConsents } from '../support/db-helper'
import { newEmail, registerAndActivate, login, PASSWORD, seedAdmin } from '../support/member-flow'
import type { MailpitClient } from '../support/mailpit-client'

const CALLBACK_URL = 'https://example.com/callback'

function serviceCall(
  portEnv: string | undefined,
  defaultPort: number,
  hostHeader: string,
  method: string,
  path: string,
  headers: Record<string, string>,
  body?: string,
) {
  const port = Number(portEnv || defaultPort)
  return new Promise<{ status: number; body: Record<string, any> }>((resolve, reject) => {
    const req = http.request(
      { host: '127.0.0.1', port, method, path, headers: { Host: hostHeader, ...headers } },
      (res) => {
        let data = ''
        res.on('data', (chunk) => (data += chunk))
        res.on('end', () => {
          let parsed: Record<string, any> = {}
          try {
            parsed = JSON.parse(data)
          } catch {
            parsed = { raw: data }
          }
          resolve({ status: res.statusCode ?? 0, body: parsed })
        })
      },
    )
    req.on('error', reject)
    req.end(body)
  })
}

const authCall = (method: string, path: string, headers: Record<string, string>, body?: string) =>
  serviceCall(process.env.E2E_AUTH_PORT, 8091, 'auth.1111.com.tw:8091', method, path, headers, body)

const memberApiCall = (method: string, path: string, headers: Record<string, string>) =>
  serviceCall(process.env.E2E_MEMBER_PORT, 8080, 'member.1111.com.tw:8080', method, path, headers)

function createPkce() {
  const verifier = crypto.randomBytes(32).toString('base64url')
  const challenge = crypto.createHash('sha256').update(verifier).digest('base64url')
  return { verifier, challenge }
}

async function setupApprovedOAuthClient(page: Page, browser: Browser, mailpit: MailpitClient) {
  await seedAdmin(new MemberPage(page), mailpit)
  const devEmail = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, devEmail)
  await login(member, devEmail)

  const dev = new DeveloperPage(page)
  const appName = `E2E Field Consent ${Date.now()}`
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: appName, description: '欄位授權 E2E 測試應用', contactEmail: devEmail })
  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  const appId = page.url().split('/').pop()!

  const adminCtx = await browser.newContext()
  const adminPage = await adminCtx.newPage()
  const adminEmail = newEmail()
  await registerAndActivate(new MemberPage(adminPage), mailpit, adminEmail)
  promoteToAdmin(adminEmail)
  await login(new MemberPage(adminPage), adminEmail)
  const admin = new AdminPage(adminPage)
  await admin.gotoAppDetail(appId)
  await admin.clickApprove()
  await expect(adminPage.getByText('啟用中', { exact: true })).toBeVisible()
  await adminCtx.close()

  await dev.gotoOAuth(appId)
  await dev.fillOAuthForm({
    redirectUri: CALLBACK_URL,
    clientType: 'Confidential',
    scopes: ['openid', 'profile', 'email'],
  })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()

  await dev.issueSecret()
  const clientSecret = await dev.getIssuedSecretText()
  const clientId = await dev.getClientId()
  expect(clientId).toBeTruthy()

  return { appId, appName, clientId, clientSecret }
}

async function submitAndCaptureCallback(page: Page, action: () => Promise<void>) {
  const callbackReq = page.waitForRequest((req) => {
    const u = new URL(req.url())
    return `${u.origin}${u.pathname}` === CALLBACK_URL
  })
  const [req] = await Promise.all([callbackReq, action()])
  return new URL(req.url())
}

function exchangeCode(clientId: string, clientSecret: string, code: string, verifier: string) {
  return authCall(
    'POST',
    '/connect/token',
    { 'Content-Type': 'application/x-www-form-urlencoded' },
    new URLSearchParams({
      grant_type: 'authorization_code',
      code,
      redirect_uri: CALLBACK_URL,
      client_id: clientId,
      client_secret: clientSecret,
      code_verifier: verifier,
    }).toString(),
  )
}

test('同意畫面逐欄呈現使用目的與尚未填寫狀態，並套用 UserInfo/Profile 統一過濾', async ({ page, browser, mailpit }) => {
  const { appId, appName, clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  seedApprovedFieldConsents(appId, [
    { field: 'nickname', required: true, purpose: '顯示您的帳號名稱' },
    { field: 'email', required: false, purpose: '寄送活動通知信' },
    { field: 'birthday', required: false, purpose: '提供生日優惠券' },
    { field: 'phone_number', required: false, purpose: '簡訊通知職缺進度' },
  ])

  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const ctx = await browser.newContext()
  const userPage = await ctx.newPage()
  const userEmail = newEmail()
  await registerAndActivate(new MemberPage(userPage), mailpit, userEmail)
  await ctx.clearCookies()

  try {
    const consent = new AuthorizeConsentPage(userPage)
    await consent.gotoAuthorize({
      client_id: clientId,
      response_type: 'code',
      redirect_uri: CALLBACK_URL,
      scope: 'openid profile email',
      state,
      code_challenge: challenge,
      code_challenge_method: 'S256',
    })

    await expect(userPage.getByRole('heading', { name: '會員登入' })).toBeVisible()
    await consent.login(userEmail, PASSWORD)
    await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
    await expect(consent.approveButton()).toBeVisible()
    await expect(userPage.getByText(appName)).toBeVisible()

    // 確認逐欄顯示名稱、必要/選填、目的與「尚未填寫」
    await expect(userPage.getByText('顯示您的帳號名稱')).toBeVisible()
    await expect(userPage.getByText('寄送活動通知信')).toBeVisible()
    await expect(userPage.getByText('提供生日優惠券')).toBeVisible()
    await expect(userPage.getByText('簡訊通知職缺進度')).toBeVisible()
    await expect(userPage.getByText('尚未填寫')).toHaveCount(2)

    // 必要欄位 nickname 不可取消勾選
    const nicknameBox = userPage.locator('#field-nickname')
    await expect(nicknameBox).toBeChecked()
    await expect(nicknameBox).toBeDisabled()

    // 取消勾選選填欄位 email，保留其餘欄位
    const emailBox = userPage.locator('#field-email')
    await expect(emailBox).toBeChecked()
    await expect(emailBox).toBeEnabled()
    await emailBox.uncheck()

    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const code = cb.searchParams.get('code')
    expect(code).toBeTruthy()

    const tokenRes = await exchangeCode(clientId, clientSecret, code!, verifier)
    expect(tokenRes.status).toBe(200)
    const accessToken = tokenRes.body.access_token as string

    const userInfoRes = await authCall('GET', '/connect/userinfo', {
      Authorization: `Bearer ${accessToken}`,
    })
    expect(userInfoRes.status).toBe(200)
    expect(userInfoRes.body.nickname).toBe('E2E 測試員')
    expect(userInfoRes.body.email).toBeUndefined()
    expect(userInfoRes.body.birthday).toBeNull()
    expect(userInfoRes.body.phone_number).toBeNull()

    const profileRes = await memberApiCall('GET', '/api/v1/member/profile', {
      Authorization: `Bearer ${accessToken}`,
    })
    expect(profileRes.status).toBe(200)
    expect(profileRes.body.nickname).toBe('E2E 測試員')
    expect(profileRes.body.email).toBeUndefined()
    expect(profileRes.body.birthday).toBeNull()
    expect(profileRes.body.phone_number).toBeNull()
    expect(profileRes.body.status).toBeUndefined()
    expect(profileRes.body.authSource).toBeUndefined()
    expect(profileRes.body.createdAt).toBeUndefined()
    expect(profileRes.body.updatedAt).toBeUndefined()
  } finally {
    await ctx.close()
  }
})

test('已連結應用程式顯示授權欄位、可個別收回選填欄位並立即生效、必要欄位不可單獨收回', async ({
  page,
  browser,
  mailpit,
}) => {
  const { appId, appName, clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  seedApprovedFieldConsents(appId, [
    { field: 'nickname', required: true, purpose: '顯示您的帳號名稱' },
    { field: 'email', required: false, purpose: '寄送活動通知信' },
  ])

  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const ctx = await browser.newContext()
  const userPage = await ctx.newPage()
  const userEmail = newEmail()
  await registerAndActivate(new MemberPage(userPage), mailpit, userEmail)
  await ctx.clearCookies()

  try {
    const consent = new AuthorizeConsentPage(userPage)
    await consent.gotoAuthorize({
      client_id: clientId,
      response_type: 'code',
      redirect_uri: CALLBACK_URL,
      scope: 'openid profile email',
      state,
      code_challenge: challenge,
      code_challenge_method: 'S256',
    })
    await consent.login(userEmail, PASSWORD)
    await expect(consent.approveButton()).toBeVisible()
    await expect(userPage.getByText('寄送活動通知信')).toBeVisible()

    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const tokenRes = await exchangeCode(clientId, clientSecret, cb.searchParams.get('code')!, verifier)
    expect(tokenRes.status).toBe(200)
    const accessToken = tokenRes.body.access_token as string

    // 導向已連結應用程式頁面
    await userPage.goto('http://member.1111.com.tw:8080/connected-apps')
    await expect(userPage.getByRole('heading', { name: '已連結的應用程式' })).toBeVisible()
    await expect(userPage.getByText('載入中...')).toBeHidden()
    await expect(userPage.getByText(appName)).toBeVisible()

    // 顯示已授權欄位與必要欄位提示
    await expect(userPage.getByText('必要欄位僅能透過解除整個應用程式連結來收回')).toBeVisible()
    await expect(userPage.getByRole('button', { name: '收回 暱稱' })).toHaveCount(0)

    // 收回選填欄位 Email
    const revokeEmailBtn = userPage.getByRole('button', { name: '收回 Email' })
    await expect(revokeEmailBtn).toBeVisible()
    await revokeEmailBtn.click()
    await expect(revokeEmailBtn).toBeHidden()

    // 現有 Token 立即不再回傳 email，但仍保留 nickname
    const userInfoAfter = await authCall('GET', '/connect/userinfo', {
      Authorization: `Bearer ${accessToken}`,
    })
    expect(userInfoAfter.status).toBe(200)
    expect(userInfoAfter.body.nickname).toBe('E2E 測試員')
    expect(userInfoAfter.body.email).toBeUndefined()

    const profileAfter = await memberApiCall('GET', '/api/v1/member/profile', {
      Authorization: `Bearer ${accessToken}`,
    })
    expect(profileAfter.status).toBe(200)
    expect(profileAfter.body.nickname).toBe('E2E 測試員')
    expect(profileAfter.body.email).toBeUndefined()
  } finally {
    await ctx.close()
  }
})

test('應用核准新增必要欄位後會員拒絕，導回 access_denied 且保留原有授權', async ({
  page,
  browser,
  mailpit,
}) => {
  const { appId, clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  seedApprovedFieldConsents(appId, [
    { field: 'nickname', required: true, purpose: '顯示您的帳號名稱' },
    { field: 'email', required: false, purpose: '寄送活動通知信' },
  ])

  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const ctx = await browser.newContext()
  const userPage = await ctx.newPage()
  const userEmail = newEmail()
  await registerAndActivate(new MemberPage(userPage), mailpit, userEmail)
  await ctx.clearCookies()

  try {
    const consent = new AuthorizeConsentPage(userPage)
    await consent.gotoAuthorize({
      client_id: clientId,
      response_type: 'code',
      redirect_uri: CALLBACK_URL,
      scope: 'openid profile email',
      state,
      code_challenge: challenge,
      code_challenge_method: 'S256',
    })
    await consent.login(userEmail, PASSWORD)
    await expect(consent.approveButton()).toBeVisible()
    await expect(userPage.getByText('寄送活動通知信')).toBeVisible()

    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const tokenRes = await exchangeCode(clientId, clientSecret, cb.searchParams.get('code')!, verifier)
    expect(tokenRes.status).toBe(200)
    const accessToken = tokenRes.body.access_token as string

    // 應用核准新增必要欄位 birthday
    seedApprovedFieldConsents(appId, [
      { field: 'nickname', required: true, purpose: '顯示您的帳號名稱' },
      { field: 'email', required: false, purpose: '寄送活動通知信' },
      { field: 'birthday', required: true, purpose: '年齡驗證' },
    ])

    // 再次發起授權，必須重新進入同意頁，會員點擊拒絕
    const pkce2 = createPkce()
    await consent.gotoAuthorize({
      client_id: clientId,
      response_type: 'code',
      redirect_uri: CALLBACK_URL,
      scope: 'openid profile email',
      state: 'state-reconsent',
      code_challenge: pkce2.challenge,
      code_challenge_method: 'S256',
    })
    await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
    await expect(consent.approveButton()).toBeVisible()
    await expect(userPage.getByText('年齡驗證')).toBeVisible()

    const denyCb = await submitAndCaptureCallback(userPage, () => consent.deny())
    expect(denyCb.searchParams.get('error')).toBe('access_denied')

    // 原有授權與欄位不受影響
    const userInfoRes = await authCall('GET', '/connect/userinfo', {
      Authorization: `Bearer ${accessToken}`,
    })
    expect(userInfoRes.status).toBe(200)
    expect(userInfoRes.body.nickname).toBe('E2E 測試員')
    expect(userInfoRes.body.email).toBe(userEmail)
    expect(userInfoRes.body.birthday).toBeUndefined()
  } finally {
    await ctx.close()
  }
})
