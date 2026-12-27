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

const THIRD_PARTY_CALLBACK = 'https://example.com/callback'
const FIRST_PARTY_CALLBACK = 'http://member.1111.com.tw:8080/oauth/callback'

function serviceCall(
  portEnv: string,
  defaultPort: number,
  hostHeader: string,
  method: string,
  path: string,
  headers: Record<string, string>,
  body?: string,
) {
  const port = Number(process.env[portEnv] || defaultPort)
  return new Promise<{ status: number; body: Record<string, any> }>((resolve, reject) => {
    const req = http.request(
      { host: '127.0.0.1', port, method, path, headers: { Host: hostHeader, ...headers } },
      (res) => {
        let data = ''
        res.on('data', (chunk) => (data += chunk))
        res.on('end', () => {
          let parsed: Record<string, any> = {}
          try { parsed = JSON.parse(data) } catch { parsed = { raw: data } }
          resolve({ status: res.statusCode ?? 0, body: parsed })
        })
      },
    )
    req.on('error', reject)
    req.end(body)
  })
}

const authCall = (method: string, path: string, headers: Record<string, string>, body?: string) =>
  serviceCall('E2E_AUTH_PORT', 8091, 'auth.1111.com.tw:8091', method, path, headers, body)

const memberApiCall = (method: string, path: string, headers: Record<string, string>, body?: string) =>
  serviceCall('E2E_MEMBER_PORT', 8080, 'member.1111.com.tw:8080', method, path, headers, body)

function createPkce() {
  const verifier = crypto.randomBytes(32).toString('base64url')
  const challenge = crypto.createHash('sha256').update(verifier).digest('base64url')
  return { verifier, challenge }
}

async function setupApprovedThirdPartyClient(page: Page, browser: Browser, mailpit: MailpitClient) {
  await seedAdmin(new MemberPage(page), mailpit)
  const devEmail = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, devEmail)
  await login(member, devEmail)

  const dev = new DeveloperPage(page)
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: `E2E 187 ThirdParty ${Date.now()}`, description: '第三方個人檔案寫入測試', contactEmail: devEmail })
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
    redirectUri: THIRD_PARTY_CALLBACK,
    clientType: 'Confidential',
    scopes: ['openid', 'profile', 'email'],
  })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()

  await dev.issueSecret()
  const clientSecret = await dev.getIssuedSecretText()
  const clientId = await dev.getClientId()
  expect(clientId).toBeTruthy()

  return { appId, clientId, clientSecret }
}

async function submitAndCaptureCallback(page: Page, callbackBase: string, action: () => Promise<void>) {
  const callbackReq = page.waitForRequest((req) => {
    const u = new URL(req.url())
    return `${u.origin}${u.pathname}` === callbackBase
  })
  const [req] = await Promise.all([callbackReq, action()])
  return new URL(req.url())
}

test.describe('個人檔案寫入端點限第一方 (#187)', () => {
  test('第一方瀏覽器（Session Cookie）透過會員中心編輯顯示名稱成功', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    await member.gotoAccountEdit()
    await expect(page.locator('#displayName')).toBeVisible()
    await page.locator('#displayName').fill('第一方瀏覽器新名稱')
    await Promise.all([
      page.waitForResponse((r) => r.url().includes('/api/v1/member/profile') && r.request().method() === 'PATCH' && r.status() === 200),
      page.getByRole('button', { name: '儲存', exact: true }).click(),
    ])

    await member.gotoProfile()
    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    expect(await member.getProfileData()).toMatchObject({ email, displayName: '第一方瀏覽器新名稱' })
  })

  test('第一方 Client（member-web-spa）的 Token 具 profile 範疇呼叫 PATCH 個人檔案成功', async ({ page, mailpit }) => {
    const member = new MemberPage(page)
    const email = newEmail()
    await registerAndActivate(member, mailpit, email)
    await login(member, email)

    const { verifier, challenge } = createPkce()
    const state = crypto.randomUUID()
    const consent = new AuthorizeConsentPage(page)

    const cb = await submitAndCaptureCallback(page, FIRST_PARTY_CALLBACK, () =>
      consent.gotoAuthorize({
        client_id: 'member-web-spa',
        response_type: 'code',
        redirect_uri: FIRST_PARTY_CALLBACK,
        scope: 'openid profile',
        state,
        code_challenge: challenge,
        code_challenge_method: 'S256',
      }),
    )
    const code = cb.searchParams.get('code')
    expect(code).toBeTruthy()
    expect(cb.searchParams.get('state')).toBe(state)

    const tokenRes = await authCall(
      'POST',
      '/connect/token',
      { 'Content-Type': 'application/x-www-form-urlencoded' },
      new URLSearchParams({
        grant_type: 'authorization_code',
        code: code!,
        redirect_uri: FIRST_PARTY_CALLBACK,
        client_id: 'member-web-spa',
        code_verifier: verifier,
      }).toString(),
    )
    expect(tokenRes.status).toBe(200)
    const accessToken = tokenRes.body.access_token as string
    expect(accessToken).toBeTruthy()

    const patchRes = await memberApiCall(
      'PATCH',
      '/api/v1/member/profile',
      {
        Authorization: `Bearer ${accessToken}`,
        'Content-Type': 'application/json',
      },
      JSON.stringify({ displayName: '第一方Token新名稱' }),
    )
    expect(patchRes.status).toBe(200)
    expect(patchRes.body.displayName).toBe('第一方Token新名稱')

    await member.gotoProfile()
    await expect(page.getByRole('main').getByText(email)).toBeVisible()
    expect(await member.getProfileData()).toMatchObject({ email, displayName: '第一方Token新名稱' })
  })

  test('第三方 Client 的 Token 即使具 profile 範疇呼叫 PATCH 個人檔案也回 403，且畫面與資料不變', async ({ page, browser, mailpit }) => {
    const { appId, clientId, clientSecret } = await setupApprovedThirdPartyClient(page, browser, mailpit)
    seedApprovedFieldConsents(appId, [{ field: 'nickname', required: false, purpose: '顯示您的暱稱' }])
    const { verifier, challenge } = createPkce()
    const state = crypto.randomUUID()

    const ctx = await browser.newContext()
    const userPage = await ctx.newPage()
    const userEmail = newEmail()
    const userMember = new MemberPage(userPage)
    await registerAndActivate(userMember, mailpit, userEmail)
    await ctx.clearCookies()

    try {
      const consent = new AuthorizeConsentPage(userPage)
      await consent.gotoAuthorize({
        client_id: clientId,
        response_type: 'code',
        redirect_uri: THIRD_PARTY_CALLBACK,
        scope: 'openid profile email',
        state,
        code_challenge: challenge,
        code_challenge_method: 'S256',
      })
      await expect(userPage.getByRole('heading', { name: '會員登入' })).toBeVisible()
      await consent.login(userEmail, PASSWORD)
      await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
      await expect(consent.approveButton()).toBeVisible()

      const cb = await submitAndCaptureCallback(userPage, THIRD_PARTY_CALLBACK, () => consent.approve())
      const code = cb.searchParams.get('code')
      expect(code).toBeTruthy()

      const tokenRes = await authCall(
        'POST',
        '/connect/token',
        { 'Content-Type': 'application/x-www-form-urlencoded' },
        new URLSearchParams({
          grant_type: 'authorization_code',
          code: code!,
          redirect_uri: THIRD_PARTY_CALLBACK,
          client_id: clientId,
          client_secret: clientSecret,
          code_verifier: verifier,
        }).toString(),
      )
      expect(tokenRes.status).toBe(200)
      const accessToken = tokenRes.body.access_token as string

      // 讀取仍被允許（第三方依欄位授權回傳 nickname）
      const getRes = await memberApiCall('GET', '/api/v1/member/profile', {
        Authorization: `Bearer ${accessToken}`,
      })
      expect(getRes.status).toBe(200)
      expect(getRes.body.nickname).toBe('E2E 測試員')

      // 寫入必須回 403
      const patchRes = await memberApiCall(
        'PATCH',
        '/api/v1/member/profile',
        {
          Authorization: `Bearer ${accessToken}`,
          'Content-Type': 'application/json',
        },
        JSON.stringify({ displayName: '第三方竄改名稱', jobTitle: '駭客' }),
      )
      expect(patchRes.status).toBe(403)

      // 確認會員資料與畫面皆未改變（先等畫面載入完成再斷言）
      await userMember.gotoProfile()
      await expect(userPage.getByRole('main').getByText(userEmail)).toBeVisible()
      expect(await userMember.getProfileData()).toMatchObject({ email: userEmail, displayName: 'E2E 測試員' })

      const afterGetRes = await userMember.api('GET', '/api/v1/member/profile')
      expect(afterGetRes.status).toBe(200)
      expect(afterGetRes.body.displayName).toBe('E2E 測試員')
      expect(afterGetRes.body.jobTitle ?? null).toBeNull()
    } finally {
      await ctx.close()
    }
  })
})
