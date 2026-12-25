import crypto from 'node:crypto'
import http from 'node:http'
import type { Browser, Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { promoteToAdmin } from '../support/db-helper'
import { newEmail, registerAndActivate, login, PASSWORD, seedAdmin } from '../support/member-flow'
import type { MailpitClient } from '../support/mailpit-client'

const CALLBACK_URL = 'https://example.com/callback'

function authCall(method: string, path: string, headers: Record<string, string>, body?: string) {
  const port = Number(process.env.E2E_AUTH_PORT || 8091)
  return new Promise<{ status: number; body: Record<string, any> }>((resolve, reject) => {
    const req = http.request(
      { host: '127.0.0.1', port, method, path, headers: { Host: 'auth.1111.com.tw:8091', ...headers } },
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

function createPkce() {
  const verifier = crypto.randomBytes(32).toString('base64url')
  const challenge = crypto.createHash('sha256').update(verifier).digest('base64url')
  return { verifier, challenge }
}

/** 建立已核准的第三方 Confidential OAuth Client（Explicit Consent） */
async function setupApprovedOAuthClient(page: Page, browser: Browser, mailpit: MailpitClient) {
  await seedAdmin(new MemberPage(page), mailpit)
  const devEmail = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, devEmail)
  await login(member, devEmail)

  const dev = new DeveloperPage(page)
  const appName = `E2E OAuth ${Date.now()}`
  await dev.gotoNewApp()
  await dev.fillAppForm({ name: appName, description: 'OAuth PKCE E2E 測試應用', contactEmail: devEmail })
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

  return { appName, clientId, clientSecret }
}

/** 註冊一般會員並在獨立瀏覽器情境發起 /connect/authorize（導向登入後停在 Consent 畫面） */
async function startAuthorizeFlow(
  browser: Browser,
  mailpit: MailpitClient,
  clientId: string,
  state: string,
  challenge: string,
) {
  const ctx = await browser.newContext()
  const userPage = await ctx.newPage()
  const userEmail = newEmail()
  await registerAndActivate(new MemberPage(userPage), mailpit, userEmail)
  await ctx.clearCookies()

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

  return { ctx, userPage, userEmail, consent }
}

/** 在不連外網的情況下送出表單並攔截轉址至 CALLBACK_URL 的請求 */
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

test('PKCE 授權碼 + Consent 同意全鏈路：換票與 UserInfo 驗證', async ({ page, browser, mailpit }) => {
  const { appName, clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const { ctx, userPage, userEmail, consent } = await startAuthorizeFlow(browser, mailpit, clientId, state, challenge)
  try {
    await expect(userPage.getByText(appName)).toBeVisible()
    await expect(consent.scopeLabels()).toHaveText([
      '確認您的身分',
      '讀取您的基本個人資料（暱稱）',
      '讀取您的電子郵件',
    ])

    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const code = cb.searchParams.get('code')
    expect(code).toBeTruthy()
    expect(cb.searchParams.get('state')).toBe(state)

    const tokenRes = await exchangeCode(clientId, clientSecret, code!, verifier)
    expect(tokenRes.status).toBe(200)
    expect(tokenRes.body.access_token).toBeTruthy()
    expect(tokenRes.body.id_token).toBeTruthy()

    const idPayload = JSON.parse(Buffer.from(tokenRes.body.id_token.split('.')[1], 'base64url').toString('utf8'))
    expect(idPayload.aud).toBe(clientId)
    expect(idPayload.iss).toMatch(/^http:\/\/auth\.1111\.com\.tw:8091\/?$/)

    const userInfoRes = await authCall('GET', '/connect/userinfo', {
      Authorization: `Bearer ${tokenRes.body.access_token}`,
    })
    expect(userInfoRes.status).toBe(200)
    expect(userInfoRes.body.sub).toBe(idPayload.sub)
    expect(userInfoRes.body.nickname).toBe('E2E 測試員')
    expect(userInfoRes.body.email).toBe(userEmail)
    expect(userInfoRes.body.email_verified).toBe(true)
  } finally {
    await ctx.close()
  }
})

test('Consent 拒絕同意：導回 Callback 並帶 error=access_denied 與 state', async ({ page, browser, mailpit }) => {
  const { clientId } = await setupApprovedOAuthClient(page, browser, mailpit)
  const { challenge } = createPkce()
  const state = crypto.randomUUID()

  const { ctx, userPage, consent } = await startAuthorizeFlow(browser, mailpit, clientId, state, challenge)
  try {
    const cb = await submitAndCaptureCallback(userPage, () => consent.deny())
    expect(cb.searchParams.get('error')).toBe('access_denied')
    expect(cb.searchParams.get('state')).toBe(state)
    expect(cb.searchParams.get('code')).toBeNull()
  } finally {
    await ctx.close()
  }
})

test('PKCE 驗證失敗：錯誤 code_verifier 換票回傳 400 invalid_grant', async ({ page, browser, mailpit }) => {
  const { clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const { ctx, userPage, consent } = await startAuthorizeFlow(browser, mailpit, clientId, state, challenge)
  try {
    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const code = cb.searchParams.get('code')
    expect(code).toBeTruthy()

    const wrongVerifier = crypto.randomBytes(32).toString('base64url')
    const failRes = await exchangeCode(clientId, clientSecret, code!, wrongVerifier)
    expect(failRes.status).toBe(400)
    expect(failRes.body.error).toBe('invalid_grant')
    expect(failRes.body.access_token).toBeUndefined()

    const retryRes = await exchangeCode(clientId, clientSecret, code!, verifier)
    expect(retryRes.status).toBe(200)
    expect(retryRes.body.access_token).toBeTruthy()
  } finally {
    await ctx.close()
  }
})

test('Consent 縮減授權範疇：取消勾選 email 後 UserInfo 不含 email', async ({ page, browser, mailpit }) => {
  const { clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const { ctx, userPage, consent } = await startAuthorizeFlow(browser, mailpit, clientId, state, challenge)
  try {
    await consent.setScope('email', false)
    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const code = cb.searchParams.get('code')
    expect(code).toBeTruthy()

    const tokenRes = await exchangeCode(clientId, clientSecret, code!, verifier)
    expect(tokenRes.status).toBe(200)

    const userInfoRes = await authCall('GET', '/connect/userinfo', {
      Authorization: `Bearer ${tokenRes.body.access_token}`,
    })
    expect(userInfoRes.status).toBe(200)
    expect(userInfoRes.body.sub).toBeTruthy()
    expect(userInfoRes.body.nickname).toBe('E2E 測試員')
    expect(userInfoRes.body.email).toBeUndefined()
    expect(userInfoRes.body.email_verified).toBeUndefined()
  } finally {
    await ctx.close()
  }
})

test('OAuth consent 遇 2FA 強制驗證時導向 /two-factor 並帶 returnUrl，啟用後接回原授權', async ({ page, browser, mailpit }) => {
  const { clientId, clientSecret } = await setupApprovedOAuthClient(page, browser, mailpit)
  const { verifier, challenge } = createPkce()
  const state = crypto.randomUUID()

  const { ctx, userPage, userEmail, consent } = await startAuthorizeFlow(browser, mailpit, clientId, state, challenge)
  try {
    // 進入同意頁後升為未啟用 2FA 的超級管理員，重載觸發 Consent GET 回傳 403 two-factor-required（含 returnUrl）
    promoteToAdmin(userEmail, 'super_admin')
    await userPage.reload()

    await expect(userPage).toHaveURL(/\/two-factor\?returnUrl=.+/)
    const returnUrl = new URL(userPage.url()).searchParams.get('returnUrl')
    expect(returnUrl).toBeTruthy()
    const parsedReturnUrl = new URL(returnUrl!)
    expect(parsedReturnUrl.pathname).toBe('/connect/authorize')
    expect(parsedReturnUrl.searchParams.get('client_id')).toBe(clientId)
    expect(parsedReturnUrl.searchParams.get('state')).toBe(state)
    await expect(userPage.getByRole('heading', { name: '二階段驗證' })).toBeVisible()

    // 完成 Email OTP 綁定
    await userPage.locator('#password').fill(PASSWORD)
    await userPage.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
    const otpCode = await mailpit.waitForCode(userEmail)
    await userPage.locator('#enableEmailCode').fill(otpCode)
    await userPage.getByRole('button', { name: '綁定', exact: true }).click()

    // 選 A：顯示一次性復原碼後，按「繼續」按鈕才導回原授權的同意頁
    await expect(userPage.locator('section', { hasText: '請立即抄下復原碼' })).toBeVisible()
    await userPage.getByRole('button', { name: '繼續', exact: true }).click()
    await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
    await expect(consent.approveButton()).toBeVisible()

    const cb = await submitAndCaptureCallback(userPage, () => consent.approve())
    const code = cb.searchParams.get('code')
    expect(code).toBeTruthy()
    expect(cb.searchParams.get('state')).toBe(state)

    const tokenRes = await exchangeCode(clientId, clientSecret, code!, verifier)
    expect(tokenRes.status).toBe(200)
    expect(tokenRes.body.access_token).toBeTruthy()
  } finally {
    await ctx.close()
  }
})

test('失敗路徑：帶外部惡意 returnUrl 進入 /two-factor 啟用 2FA 後不導向站外（Open Redirect 防護）', async ({ page, mailpit }) => {
  const member = new MemberPage(page)
  const email = newEmail()
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await page.goto(`http://member.1111.com.tw:8080/two-factor?returnUrl=${encodeURIComponent('https://evil.example.com/phish')}`)
  await expect(page.getByRole('heading', { name: '二階段驗證' })).toBeVisible()

  await page.locator('#password').fill(PASSWORD)
  await page.getByRole('button', { name: '寄出驗證碼到我的信箱' }).click()
  const otpCode = await mailpit.waitForCode(email)
  await page.locator('#enableEmailCode').fill(otpCode)
  await page.getByRole('button', { name: '綁定', exact: true }).click()
  await expect(page.locator('section', { hasText: '請立即抄下復原碼' })).toBeVisible()

  const continueBtn = page.getByRole('button', { name: '繼續', exact: true })
  if (await continueBtn.isVisible()) {
    await continueBtn.click()
    await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/member$/)
  }
  expect(new URL(page.url()).hostname).toBe('member.1111.com.tw')
})
