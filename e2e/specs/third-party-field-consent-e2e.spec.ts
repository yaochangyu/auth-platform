import crypto from 'node:crypto'
import http from 'node:http'
import type { Browser, Page } from '@playwright/test'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { promoteToAdmin } from '../support/db-helper'
import { newEmail, newPhone, registerAndActivate, login, PASSWORD, seedAdmin } from '../support/member-flow'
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

async function fetchUserInfoAndProfile(accessToken: string) {
  const headers = { Authorization: `Bearer ${accessToken}` }
  const [userInfo, profile] = await Promise.all([
    authCall('GET', '/connect/userinfo', headers),
    memberApiCall('GET', '/api/v1/member/profile', headers),
  ])
  expect(userInfo.status).toBe(200)
  expect(profile.status).toBe(200)
  return { userInfo: userInfo.body, profile: profile.body }
}

async function loginAsDeveloperAndAdmin(page: Page, browser: Browser, mailpit: MailpitClient) {
  await seedAdmin(new MemberPage(page), mailpit)
  const devEmail = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, devEmail)
  await login(member, devEmail)

  const adminCtx = await browser.newContext()
  const adminPage = await adminCtx.newPage()
  const adminEmail = newEmail()
  await registerAndActivate(new MemberPage(adminPage), mailpit, adminEmail)
  promoteToAdmin(adminEmail)
  await login(new MemberPage(adminPage), adminEmail)

  return { devEmail, adminCtx, adminPage }
}

test('第三方會員資料欄位授權跨系統端到端流程（申請審核、同意過濾、個別收回、擴張重審拒絕與縮減立即生效）', async ({
  page,
  browser,
  mailpit,
}) => {
  const { devEmail, adminCtx, adminPage } = await loginAsDeveloperAndAdmin(page, browser, mailpit)
  const dev = new DeveloperPage(page)
  const admin = new AdminPage(adminPage)

  const memberCtx = await browser.newContext()
  const userPage = await memberCtx.newPage()

  try {
    // 1. 開發者申請欄位（含必要/選填與目的）→ 管理員審核通過
    const appName = `E2E 跨系統欄位授權 ${Date.now()}`
    await dev.gotoNewApp()
    await dev.fillAppForm({
      name: appName,
      description: '第三方欄位授權完整端到端測試',
      contactEmail: devEmail,
    })

    const fieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
    await expect(fieldSection).toBeVisible()

    await fieldSection.getByRole('checkbox', { name: '暱稱', exact: true }).check()
    await fieldSection.getByLabel('暱稱 設為必要欄位').check()
    await fieldSection.getByLabel('暱稱 使用目的').fill('顯示您的公開暱稱')

    await fieldSection.getByRole('checkbox', { name: 'Email', exact: true }).check()
    await fieldSection.getByLabel('Email 使用目的').fill('寄送系統通知信')

    await fieldSection.getByRole('checkbox', { name: '學歷', exact: true }).check()
    await fieldSection.getByLabel('學歷 使用目的').fill('提供職缺學歷配對')

    await fieldSection.getByRole('checkbox', { name: '手機號碼', exact: true }).check()
    await fieldSection.getByLabel('手機號碼 使用目的').fill('簡訊通知面試進度')

    await dev.submitAppForm()
    await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
    const appId = page.url().split('/').pop()!

    await admin.gotoAppDetail(appId)
    const adminFieldSection = adminPage.getByRole('region', { name: '申請的會員資料欄位' })
    await expect(adminFieldSection).toContainText('暱稱')
    await expect(adminFieldSection).toContainText('顯示您的公開暱稱')
    await expect(adminFieldSection).toContainText('手機號碼')
    await admin.clickApprove()
    await expect(adminPage.getByText('啟用中', { exact: true })).toBeVisible()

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

    // 2. 會員（含已填寫但未驗證的手機號碼）於同意畫面看到目的與「尚未填寫」標示並取消部分選填
    const userEmail = newEmail()
    await registerAndActivate(new MemberPage(userPage), mailpit, userEmail, newPhone())
    await memberCtx.clearCookies()

    const pkce1 = createPkce()
    const consent = new AuthorizeConsentPage(userPage)
    await consent.gotoAuthorize({
      client_id: clientId,
      response_type: 'code',
      redirect_uri: CALLBACK_URL,
      scope: 'openid profile email',
      state: crypto.randomUUID(),
      code_challenge: pkce1.challenge,
      code_challenge_method: 'S256',
    })
    await consent.login(userEmail, PASSWORD)
    await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
    await expect(userPage.getByText(appName)).toBeVisible()
    await expect(userPage.getByText('顯示您的公開暱稱')).toBeVisible()
    await expect(userPage.getByText('寄送系統通知信')).toBeVisible()
    await expect(userPage.getByText('提供職缺學歷配對')).toBeVisible()
    await expect(userPage.getByText('簡訊通知面試進度')).toBeVisible()
    await expect(userPage.getByText('尚未填寫')).toHaveCount(2)

    await expect(userPage.locator('#field-nickname')).toBeChecked()
    await expect(userPage.locator('#field-nickname')).toBeDisabled()
    await expect(userPage.locator('#field-phone_number')).toBeChecked()
    await userPage.locator('#field-education').uncheck()

    const cb1 = await submitAndCaptureCallback(userPage, () => consent.approve())
    const token1 = await exchangeCode(clientId, clientSecret, cb1.searchParams.get('code')!, pkce1.verifier)
    expect(token1.status).toBe(200)
    const accessToken = token1.body.access_token as string

    // 3. 第三方呼叫 UserInfo 與 GET /api/v1/member/profile 驗證僅得已同意欄位且無內部欄位（未驗證手機回傳 null）
    const step3 = await fetchUserInfoAndProfile(accessToken)
    for (const payload of [step3.userInfo, step3.profile]) {
      expect(payload.nickname).toBe('E2E 測試員')
      expect(payload.email).toBe(userEmail)
      expect(payload.phone_number).toBeNull()
      expect(payload.education).toBeUndefined()
    }
    expect(step3.profile.status).toBeUndefined()
    expect(step3.profile.authSource).toBeUndefined()
    expect(step3.profile.createdAt).toBeUndefined()
    expect(step3.profile.updatedAt).toBeUndefined()

    // 4. 會員於已連結應用個別收回選填欄位立即生效（必要欄位提示需解除整個應用）
    await userPage.goto('http://member.1111.com.tw:8080/connected-apps')
    await expect(userPage.getByRole('heading', { name: '已連結的應用程式' })).toBeVisible()
    await expect(userPage.getByText('載入中...')).toBeHidden()
    await expect(userPage.getByText(appName)).toBeVisible()
    await expect(userPage.getByText('必要欄位僅能透過解除整個應用程式連結來收回')).toBeVisible()
    await expect(userPage.getByRole('button', { name: '收回 暱稱' })).toHaveCount(0)

    const revokePhoneBtn = userPage.getByRole('button', { name: '收回 手機號碼' })
    await expect(revokePhoneBtn).toBeVisible()
    await revokePhoneBtn.click()
    await expect(revokePhoneBtn).toBeHidden()

    const step4 = await fetchUserInfoAndProfile(accessToken)
    for (const payload of [step4.userInfo, step4.profile]) {
      expect(payload.nickname).toBe('E2E 測試員')
      expect(payload.email).toBe(userEmail)
      expect(payload.phone_number).toBeUndefined()
    }

    // 5. 上線後開發者新增必要欄位送重審（審核中照原設定運作）→ 核准後會員拒絕新增必要欄位（無法登入但原授權不受影響）
    await dev.gotoAppDetail(appId)
    const devFieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
    await devFieldSection.getByRole('checkbox', { name: '生日', exact: true }).check()
    await devFieldSection.getByLabel('生日 設為必要欄位').check()
    await devFieldSection.getByLabel('生日 使用目的').fill('驗證法定年齡')
    await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
    await expect(page.getByText('欄位變更待審核')).toBeVisible()

    // 審核中照原設定運作：既有會員 Silent SSO 仍可直接通過且不會出現新增的必要欄位
    const pkcePending = createPkce()
    const pendingCb = await submitAndCaptureCallback(userPage, () =>
      consent.gotoAuthorize({
        client_id: clientId,
        response_type: 'code',
        redirect_uri: CALLBACK_URL,
        scope: 'openid profile email',
        state: 'state-during-pending-review',
        code_challenge: pkcePending.challenge,
        code_challenge_method: 'S256',
      }).catch(() => undefined),
    )
    expect(pendingCb.searchParams.get('code')).toBeTruthy()

    // 管理員核准欄位變更
    await admin.gotoAppDetail(appId)
    const changeSection = adminPage.getByRole('region', { name: '待審欄位變更' })
    await expect(changeSection).toBeVisible()
    await changeSection.getByRole('button', { name: '核准欄位變更' }).click()
    await expect(changeSection).toHaveCount(0)

    // 核准後會員再次登入須重新同意，拒絕新增必要欄位後無法登入但原授權不受影響
    const pkce2 = createPkce()
    await consent.gotoAuthorize({
      client_id: clientId,
      response_type: 'code',
      redirect_uri: CALLBACK_URL,
      scope: 'openid profile email',
      state: 'state-deny-new-required',
      code_challenge: pkce2.challenge,
      code_challenge_method: 'S256',
    })
    await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
    await expect(userPage.getByText('驗證法定年齡')).toBeVisible()

    const denyCb = await submitAndCaptureCallback(userPage, () => consent.deny())
    expect(denyCb.searchParams.get('error')).toBe('access_denied')

    const step5 = await fetchUserInfoAndProfile(accessToken)
    for (const payload of [step5.userInfo, step5.profile]) {
      expect(payload.nickname).toBe('E2E 測試員')
      expect(payload.email).toBe(userEmail)
      expect(payload.birthday).toBeUndefined()
    }

    // 6. 移除欄位立即生效不需重審
    await dev.gotoAppDetail(appId)
    await devFieldSection.getByRole('checkbox', { name: 'Email', exact: true }).uncheck()
    await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
    await expect(page.getByText('已更新欄位設定。')).toBeVisible()
    await expect(page.getByText('欄位變更待審核')).toHaveCount(0)

    const step6 = await fetchUserInfoAndProfile(accessToken)
    for (const payload of [step6.userInfo, step6.profile]) {
      expect(payload.nickname).toBe('E2E 測試員')
      expect(payload.email).toBeUndefined()
    }
  } finally {
    await memberCtx.close()
    await adminCtx.close()
  }
})
