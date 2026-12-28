import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process'
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import type { Browser, Locator, Page } from '@playwright/test'
import type { MailpitClient } from '../support/mailpit-client'
import { test, expect } from '../support/test-fixtures'
import { MemberPage } from '../pages/member-page'
import { DeveloperPage } from '../pages/developer-page'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { promoteToAdmin } from '../support/db-helper'
import { newEmail, registerAndActivate, login, PASSWORD, seedAdmin } from '../support/member-flow'
import { e2ePort } from '../support/isolation-guard'

test.use({ permissions: ['clipboard-read', 'clipboard-write'] })

/** 以會員身分登入（SSO Cookie），再進開發者後台 */
async function signedInDeveloper(page: Page, mailpit: MailpitClient) {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)
  const dev = new DeveloperPage(page)
  await dev.gotoApps()
  await expect(page).toHaveURL(/developer\.1111\.com\.tw:8092\/apps$/)
  return { dev, email }
}

/** 送出應用申請（待審核）並回傳 id */
async function createApp(dev: DeveloperPage, email: string, name = `E2E 應用 ${Date.now()}`) {
  await dev.gotoNewApp()
  await dev.fillAppForm({ name, description: 'E2E 測試用應用', contactEmail: email, clientType: 'Public' })
  await dev.submitAppForm()
  await dev.page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  return { id: dev.page.url().split('/').pop()!, name }
}

/** 以另一個瀏覽器情境的平台管理員操作管理後台的應用詳情頁 */
async function asAdmin(browser: Browser, mailpit: MailpitClient, id: string, act: (admin: AdminPage, page: Page) => Promise<void>) {
  const context = await browser.newContext()
  const page = await context.newPage()
  const email = newEmail()
  const member = new MemberPage(page)
  await seedAdmin(member, mailpit) // 關閉 /setup；實際登入者維持 admin，不必處理 2FA
  await registerAndActivate(member, mailpit, email)
  promoteToAdmin(email) // 須在登入前：role 於換票時寫入 Token
  await login(member, email)
  const admin = new AdminPage(page)
  await admin.gotoAppDetail(id)
  await act(admin, page)
  await context.close()
}

/** 以平台管理員核准上線 */
function approveApp(browser: Browser, mailpit: MailpitClient, id: string) {
  return asAdmin(browser, mailpit, id, async (admin, page) => {
    await admin.clickApprove()
    await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
  })
}

test('SSO 身分延續：免輸入帳密且導覽列顯示會員 Email', async ({ page, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  await expect(page.locator('header nav span')).toHaveText(email)
  expect(await dev.getNavIdentity()).toBe(email)
})

test('送出應用申請顯示待審核，核准後於列表顯示啟用中', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id, name } = await createApp(dev, email)
  await expect(page.getByText('待審核', { exact: true })).toBeVisible()

  await dev.gotoApps()
  const row = page.getByRole('link', { name: new RegExp(name) })
  await expect(row).toBeVisible()
  await expect(row.getByText('待審核', { exact: true })).toBeVisible()

  await approveApp(browser, mailpit, id)
  await dev.gotoApps()
  await expect(row.getByText('啟用中', { exact: true })).toBeVisible()
})

test('OAuth 設定儲存', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)
  await dev.gotoOAuth(id)
  await dev.fillOAuthForm({ redirectUri: 'https://example.com/callback', clientType: 'Confidential' })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
  // 類型已切為 Confidential：Secret 區塊隨之出現
  await expect(page.getByRole('button', { name: '產生新 Secret' })).toBeVisible()
})

test('Client Secret 發行、明文警告與複製', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)
  await dev.gotoOAuth(id)
  await dev.fillOAuthForm({ redirectUri: 'https://example.com/callback', clientType: 'Confidential' })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
  await dev.issueSecret()
  await expect(page.getByRole('alert')).toContainText('請立即複製並妥善保存')
  const secret = await dev.getIssuedSecretText()
  expect(secret.length).toBeGreaterThan(10)

  await dev.copySecret()
  await expect(page.getByRole('button', { name: '已複製' })).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(secret)

  await dev.dismissSecret()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(page.getByText('使用中', { exact: true })).toBeVisible()
})

test('API Key 發行：ak_test_ 前綴與明文警告', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)
  await dev.gotoApiKeys(id)
  const keyName = `E2E key ${Date.now()}`
  // 後端 API Key 允許範疇僅 profile、email，無 developer_api
  await dev.fillApiKeyForm({ name: keyName, environment: 'Test', scopes: ['profile'] })
  await dev.submitApiKeyForm()

  await expect(page.getByRole('alert')).toContainText('請立即複製並妥善保存')
  const apiKey = await dev.getIssuedApiKeyText()
  expect(apiKey.startsWith('ak_test_')).toBe(true)

  await dev.copyApiKey()
  await expect(page.getByRole('button', { name: '已複製' })).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(apiKey)

  await dev.dismissApiKey()
  await expect(page.getByRole('alert')).toHaveCount(0)
  await expect(page.getByText(keyName)).toBeVisible()
})

test('開發者後台跨站登出（Single Sign-Out）：撤銷 SSO Session 並使會員中心失效', async ({ page, mailpit }) => {
  const { dev } = await signedInDeveloper(page, mailpit)

  await dev.clickLogout()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)

  // SSO Session 已撤銷：前往會員中心受保護頁應被導向登入頁
  await new MemberPage(page).gotoProfile()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login\?returnUrl=\/member/)

  // 重新前往開發者後台亦須重新登入
  await dev.gotoApps()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)
})

test('會員中心登出後，開發者後台無法以 SSO 免密登入', async ({ page, mailpit }) => {
  const email = newEmail()
  const member = new MemberPage(page)
  await registerAndActivate(member, mailpit, email)
  await login(member, email)

  await member.clickLogout()
  await expect(page).toHaveURL(/\/login$/)

  await new DeveloperPage(page).gotoApps()
  await expect(page).toHaveURL(/member\.1111\.com\.tw:8080\/login/)
})

test('應用詳情頁顯示授權數、端點一鍵複製、四語言範例碼與 M2M HMAC 驗證', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)

  // 先發行一組 Client Secret 與一組 API Key，供後續驗證範例碼絕對不含任何明文 Secret
  await dev.gotoOAuth(id)
  await dev.fillOAuthForm({ redirectUri: 'https://example.com/callback', clientType: 'Confidential' })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
  await dev.issueSecret()
  const clientSecret = await dev.getIssuedSecretText()
  await dev.dismissSecret()

  await dev.gotoApiKeys(id)
  await dev.fillApiKeyForm({ name: `Snippet Key ${Date.now()}`, environment: 'Test', scopes: ['profile'] })
  await dev.submitApiKeyForm()
  const apiKey = await dev.getIssuedApiKeyText()
  const apiSecret = await page.getByRole('alert').locator('code').nth(1).innerText()
  await dev.dismissApiKey()

  // 回到應用詳情頁並等待載入完成
  await dev.gotoAppDetail(id)
  await dev.waitForDetailLoaded()
  const clientId = await dev.getClientId()

  // 1. 授權會員數顯示為 0
  expect((await dev.getActiveMemberCountText()).trim()).toBe('0')

  // 2. 五個 OAuth 端點一鍵複製並驗證剪貼簿內容
  const expectedEndpoints: Array<['discovery' | 'jwks' | 'authorize' | 'token' | 'userinfo', string]> = [
    ['discovery', 'http://auth.1111.com.tw:8091/.well-known/openid-configuration'],
    ['jwks', 'http://auth.1111.com.tw:8091/.well-known/jwks.json'],
    ['authorize', 'http://auth.1111.com.tw:8091/connect/authorize'],
    ['token', 'http://auth.1111.com.tw:8091/connect/token'],
    ['userinfo', 'http://auth.1111.com.tw:8091/connect/userinfo'],
  ]
  for (const [key, expectedUrl] of expectedEndpoints) {
    await dev.copyEndpoint(key)
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(expectedUrl)
  }

  // 3. 四種語言頁籤都帶入該應用的 clientId 且不含任何 Secret
  const secretPattern = /\b(cs|as|ak_live|ak_test)_[A-Za-z0-9_-]{20,}/
  for (const lang of ['cURL', 'C#', 'TypeScript', 'Python'] as const) {
    const { pkce, hmac } = await dev.selectSnippetTab(lang)
    expect(pkce).toContain(clientId)
    expect(hmac).toContain('/api/v1/m2m/echo')
    expect(hmac).toContain('X-Api-Key')
    expect(hmac).toContain('X-Timestamp')
    expect(hmac).toContain('X-Signature')
    for (const code of [pkce, hmac]) {
      expect(code).not.toContain(clientSecret)
      expect(code).not.toContain(apiSecret)
      expect(code).not.toContain(apiKey)
      expect(code).not.toMatch(secretPattern)
    }
  }

  // 4. 剪貼簿不可用時提示手動複製，下次複製成功即清除
  const copyFailure = page.getByText('無法自動複製，請手動選取內容複製。')
  await page.evaluate(() => Object.defineProperty(navigator, 'clipboard', { value: undefined, configurable: true }))
  await dev.copyEndpoint('token')
  await expect(copyFailure).toBeVisible()
  await page.evaluate(() => delete (navigator as { clipboard?: unknown }).clipboard)
  await dev.copyEndpoint('token')
  await expect(copyFailure).toHaveCount(0)
})

test('OAuth 設定未載入、讀取失敗或沒有 Redirect URI 時不產生 PKCE 範例', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)

  const url = `**/api/v1/applications/${id}/oauth-client`
  const pkce = page.getByTestId('quickstart-pkce-code')
  const hmac = page.getByTestId('quickstart-hmac-code')
  let release!: () => void
  const held = new Promise<void>((resolve) => { release = resolve })
  await page.route(url, async (route) => {
    await held
    await route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ title: '伺服器錯誤', status: 500 }) })
  })

  await dev.gotoAppDetail(id)
  await expect(hmac).toBeVisible()
  await expect(page.getByText('載入中...')).toBeVisible()
  await expect(pkce).toHaveCount(0)

  release()
  await expect(page.getByText('無法取得 OAuth 設定，請重新整理')).toBeVisible()
  await expect(pkce).toHaveCount(0)
  await expect(hmac).toBeVisible()
  await expect(page.getByTestId('copy-endpoint-token')).toBeVisible()

  await page.unroute(url)
  await page.route(url, (route) =>
    route.fulfill({
      json: { clientType: 'Public', redirectUris: [], postLogoutRedirectUris: [], scopes: ['openid'], allowedScopes: ['openid'], secrets: [] },
    }),
  )
  await page.reload()
  await expect(page.getByText('請先到 OAuth 設定頁填寫 Redirect URI')).toBeVisible()
  await expect(pkce).toHaveCount(0)
})

test('退件重新送審後變更歷史立即更新；回應不是 JSON 時顯示錯誤', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await asAdmin(browser, mailpit, id, async (admin, adminPage) => {
    await admin.rejectApp('回調網址需調整')
    await expect(adminPage.getByText('已退件', { exact: true })).toBeVisible()
  })

  await dev.gotoAppDetail(id)
  await dev.waitForDetailLoaded()
  const history = dev.getActivityLogsSection()
  await expect(history.locator('li')).toHaveCount(1)

  await page.locator('#sub-redirectUris').fill('https://example.com/callback-2')
  await dev.resubmitApp('更換回調網址')
  await expect(page.getByText('已重新送出審核申請')).toBeVisible()
  await expect(history.locator('li')).toHaveCount(2)

  await page.route(`**/api/v1/applications/${id}/activity-logs*`, (route) =>
    route.fulfill({ status: 200, contentType: 'text/html', body: '<html></html>' }),
  )
  await page.reload()
  await dev.waitForDetailLoaded()
  await expect(history).toContainText('發生未預期的錯誤，請稍後再試。')
  await expect(history).not.toContainText('尚無變更紀錄')
})

type SnippetLang = 'cURL' | 'C#' | 'TypeScript' | 'Python'

function runSnippetCommand(
  lang: SnippetLang,
  dir: string,
  code: string,
  env: Record<string, string>,
  timeoutMs = 30_000,
): { proc: ChildProcessWithoutNullStreams; done: Promise<{ stdout: string; stderr: string; exitCode: number | null }> } {
  const fileMap: Record<SnippetLang, { file: string; cmd: string; args: (p: string) => string[] }> = {
    'cURL': { file: 'snippet.sh', cmd: 'bash', args: (p) => [p] },
    'Python': { file: 'snippet.py', cmd: 'python3', args: (p) => [p] },
    'TypeScript': { file: 'snippet.ts', cmd: 'node', args: (p) => [p] },
    'C#': { file: 'snippet.cs', cmd: 'dotnet', args: (p) => ['run', p] },
  }
  const spec = fileMap[lang]
  const filePath = join(dir, spec.file)
  writeFileSync(filePath, code, 'utf8')
  const proc = spawn(spec.cmd, spec.args(filePath), {
    cwd: dir,
    env: { ...process.env, ...env },
    stdio: ['pipe', 'pipe', 'pipe'],
  })

  let stdout = ''
  let stderr = ''
  proc.stdout.on('data', (chunk) => { stdout += chunk.toString('utf8') })
  proc.stderr.on('data', (chunk) => { stderr += chunk.toString('utf8') })

  const done = new Promise<{ stdout: string; stderr: string; exitCode: number | null }>((resolve, reject) => {
    const timer = setTimeout(() => {
      proc.kill('SIGKILL')
      reject(new Error(`${lang} 範例碼執行逾時（${timeoutMs}ms）\nstdout:\n${stdout}\nstderr:\n${stderr}`))
    }, timeoutMs)
    proc.on('error', (err) => {
      clearTimeout(timer)
      reject(err)
    })
    proc.on('close', (exitCode) => {
      clearTimeout(timer)
      resolve({ stdout, stderr, exitCode })
    })
  })
  return { proc, done }
}

async function waitForAuthorizeUrl(proc: ChildProcessWithoutNullStreams, timeoutMs = 20_000): Promise<string> {
  let buf = ''
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(`未於 ${timeoutMs}ms 內印出授權網址\n目前輸出:\n${buf}`)), timeoutMs)
    const onData = (chunk: Buffer) => {
      buf += chunk.toString('utf8')
      const match = buf.match(/https?:\/\/auth\.1111\.com\.tw:8091\/connect\/authorize\?[^\s]+/)
      if (match) {
        clearTimeout(timer)
        proc.stdout.off('data', onData)
        resolve(match[0])
      }
    }
    proc.stdout.on('data', onData)
  })
}

async function obtainCallbackUrl(browser: Browser, mailpit: MailpitClient, authorizeUrl: string, memberEmail?: string) {
  const ctx = await browser.newContext()
  const userPage = await ctx.newPage()
  const email = memberEmail ?? newEmail()
  if (!memberEmail) {
    await registerAndActivate(new MemberPage(userPage), mailpit, email)
    await ctx.clearCookies()
  }
  try {
    await userPage.goto(authorizeUrl)
    await expect(userPage.getByRole('heading', { name: '會員登入' })).toBeVisible()
    const callbackReq = userPage.waitForRequest((req) => req.url().startsWith('https://example.com/callback'))
    const consent = new AuthorizeConsentPage(userPage)
    await consent.login(email, PASSWORD)
    if (!memberEmail) {
      await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
      await consent.approve()
    }
    const callbackUrl = (await callbackReq).url()
    expect(new URL(callbackUrl).searchParams.getAll('code').at(-1)).toBeTruthy()
    return { callbackUrl, email }
  } finally {
    await ctx.close()
  }
}

test('應用詳情頁的四語言範例碼可實際執行 HMAC 與 PKCE（Public／Confidential）並更新授權會員數', async ({ page, browser, mailpit }) => {
  test.setTimeout(300_000)
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)

  await dev.gotoApiKeys(id)
  await dev.fillApiKeyForm({ name: `Exec Key ${Date.now()}`, environment: 'Test', scopes: ['profile'] })
  await dev.submitApiKeyForm()
  const apiKey = await dev.getIssuedApiKeyText()
  const apiSecret = await page.getByRole('alert').locator('code').nth(1).innerText()
  await dev.dismissApiKey()

  const devPort = e2ePort('E2E_DEVELOPER_PORT')
  const authPort = e2ePort('E2E_AUTH_PORT')
  const workDir = mkdtempSync(join(tmpdir(), 'e2e-192-snippets-'))
  // 合法但含各語言字串特殊字元的網址：範例必須原樣送出，且不可執行其中任何內容
  const redirectUri = `https://example.com/callback?t=$(touch PWNED)&u=$tenant&b=\`touch PWNED2\`&q="'\\n`
  const assertAuthorizeUrl = (authorizeUrl: string) => {
    const params = new URL(authorizeUrl).searchParams
    expect(params.get('redirect_uri')).toBe(redirectUri)
    expect(params.get('state')).toBeTruthy()
    expect(existsSync(join(workDir, 'PWNED'))).toBe(false)
    expect(existsSync(join(workDir, 'PWNED2'))).toBe(false)
  }

  try {
    await dev.gotoOAuth(id)
    await dev.fillOAuthForm({ redirectUri })
    await dev.submitOAuthForm()
    await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()

    await dev.gotoAppDetail(id)
    await dev.waitForDetailLoaded()
    const clientId = await dev.getClientId()

    let firstMemberEmail: string | undefined
    for (const [idx, lang] of (['cURL', 'C#', 'TypeScript', 'Python'] as const).entries()) {
      const { pkce, hmac } = await dev.selectSnippetTab(lang)
      expect(pkce).not.toContain('CLIENT_SECRET')
      if (lang === 'cURL') expect(pkce).not.toContain('python')

      const hmacCode = hmac.replaceAll('http://developer.1111.com.tw:8092', `http://127.0.0.1:${devPort}`)
      const hmacRun = runSnippetCommand(lang, workDir, hmacCode, { API_KEY: apiKey, API_SECRET: apiSecret })
      hmacRun.proc.stdin.end()
      const hmacResult = await hmacRun.done
      expect(hmacResult.exitCode, `${lang} HMAC stderr:\n${hmacResult.stderr}`).toBe(0)
      expect(hmacResult.stdout).toContain(clientId)

      const pkceCode = pkce.replaceAll(
        'http://auth.1111.com.tw:8091/connect/token',
        `http://127.0.0.1:${authPort}/connect/token`,
      )
      const pkceRun = runSnippetCommand(lang, workDir, pkceCode, {})
      const authorizeUrl = await waitForAuthorizeUrl(pkceRun.proc)
      assertAuthorizeUrl(authorizeUrl)
      const { callbackUrl, email: usedEmail } = await obtainCallbackUrl(
        browser,
        mailpit,
        authorizeUrl,
        idx === 1 ? firstMemberEmail : undefined,
      )
      if (idx === 0) {
        firstMemberEmail = usedEmail
      }
      pkceRun.proc.stdin.write(`${callbackUrl}\n`)
      pkceRun.proc.stdin.end()
      const pkceResult = await pkceRun.done
      expect(pkceResult.exitCode, `${lang} PKCE Public stderr:\n${pkceResult.stderr}`).toBe(0)
      expect(pkceResult.stdout).toContain('access_token')

      const forgedRun = runSnippetCommand(lang, workDir, pkceCode, {})
      await waitForAuthorizeUrl(forgedRun.proc)
      forgedRun.proc.stdin.end('https://example.com/callback?code=forged&state=wrong\n')
      const forged = await forgedRun.done
      expect(forged.exitCode, `${lang} 錯誤 state 應以非 0 結束`).not.toBe(0)
      expect(forged.stderr, `${lang} 錯誤 state`).toContain('state 不符')
      expect(forged.stdout).not.toContain('invalid_grant')

      if (idx <= 1) {
        await page.reload()
        await dev.waitForDetailLoaded()
        expect((await dev.getActiveMemberCountText()).trim()).toBe('1')
      }
    }

    await dev.gotoOAuth(id)
    await dev.fillOAuthForm({ redirectUri, clientType: 'Confidential' })
    await dev.submitOAuthForm()
    await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
    await dev.issueSecret()
    const clientSecret = await dev.getIssuedSecretText()
    await dev.dismissSecret()

    await dev.gotoAppDetail(id)
    await dev.waitForDetailLoaded()

    for (const lang of ['cURL', 'C#', 'TypeScript', 'Python'] as const) {
      const { pkce } = await dev.selectSnippetTab(lang)
      expect(pkce).toContain('CLIENT_SECRET')
      expect(pkce).not.toContain(clientSecret)

      const pkceCode = pkce.replaceAll(
        'http://auth.1111.com.tw:8091/connect/token',
        `http://127.0.0.1:${authPort}/connect/token`,
      )
      const pkceRun = runSnippetCommand(lang, workDir, pkceCode, { CLIENT_SECRET: clientSecret })
      const authorizeUrl = await waitForAuthorizeUrl(pkceRun.proc)
      assertAuthorizeUrl(authorizeUrl)
      const { callbackUrl } = await obtainCallbackUrl(browser, mailpit, authorizeUrl)
      pkceRun.proc.stdin.write(`${callbackUrl}\n`)
      pkceRun.proc.stdin.end()
      const pkceResult = await pkceRun.done
      expect(pkceResult.exitCode, `${lang} PKCE Confidential stderr:\n${pkceResult.stderr}`).toBe(0)
      expect(pkceResult.stdout).toContain('access_token')
    }
  } finally {
    rmSync(workDir, { recursive: true, force: true })
  }
})

type ActivityItem = { id: number; occurredAt: string; action: string; summary: string; actor: string }

const ACTION_LABELS: Record<string, string> = {
  'application.secret_issue': '發行 Client Secret',
  'application.secret_revoke': '作廢 Client Secret',
  'application.api_key_issue': '發行 API Key',
  'application.api_key_revoke': '撤銷 API Key',
  'application.oauth_config_update': '變更 OAuth 設定',
  'application.suspend': '平台停用應用程式',
}

/**
 * 重新載入詳情頁並逐列比對 API 回應。順序只以回應的 occurredAt 判斷：
 * 主機時鐘可能倒退，操作先後不代表時間先後。
 */
async function loadHistory(page: Page, history: Locator, id: string, load: () => Promise<unknown>) {
  const responded = page.waitForResponse((res) => res.url().includes(`/applications/${id}/activity-logs`) && res.ok())
  await load()
  const { items } = (await (await responded).json()) as { items: ActivityItem[] }
  const times = items.map((item) => Date.parse(item.occurredAt))
  expect(times).toEqual([...times].sort((a, b) => b - a))

  const rows = history.locator('li')
  await expect(rows).toHaveCount(items.length)
  for (const [index, item] of items.entries()) {
    const time = await page.evaluate((value) => new Date(value).toLocaleString(), item.occurredAt)
    for (const text of [ACTION_LABELS[item.action], item.summary, `${time}・${item.actor}`]) {
      await expect(rows.nth(index)).toContainText(text)
    }
  }
  return items
}

test('應用詳情頁的歷史清單顯示中文動作、前綴、分頁、管理員停用隱藏原因與後台可查紀錄', async ({ page, browser, mailpit }) => {
  const { dev, email } = await signedInDeveloper(page, mailpit)
  const { id } = await createApp(dev, email)
  await approveApp(browser, mailpit, id)

  // 發行並作廢 Client Secret
  await dev.gotoOAuth(id)
  await dev.fillOAuthForm({ redirectUri: 'https://example.com/callback', clientType: 'Confidential' })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()
  await dev.issueSecret()
  const secretPrefix = (await dev.getIssuedSecretText()).slice(0, 7)
  await dev.dismissSecret()
  await page.getByRole('button', { name: '作廢' }).first().click()
  await page.getByRole('button', { name: '確定作廢' }).click()
  await expect(page.getByText('已作廢', { exact: true })).toBeVisible()

  // 發行並撤銷 API Key
  await dev.gotoApiKeys(id)
  const keyName = `History Key ${Date.now()}`
  await dev.fillApiKeyForm({ name: keyName, environment: 'Test', scopes: ['profile'] })
  await dev.submitApiKeyForm()
  const keyPrefix = (await dev.getIssuedApiKeyText()).slice(0, 16)
  await dev.dismissApiKey()
  await page.getByRole('button', { name: '撤銷' }).first().click()
  await page.getByRole('button', { name: '確定撤銷' }).click()
  await expect(page.getByText(/已撤銷/)).toBeVisible()

  // 回到詳情頁驗證中文名稱、前綴、操作者、時間與順序
  const history = dev.getActivityLogsSection()
  const items = await loadHistory(page, history, id, () => dev.gotoAppDetail(id))
  expect(items.map((item) => item.action).sort()).toEqual([
    'application.api_key_issue',
    'application.api_key_revoke',
    'application.oauth_config_update',
    'application.oauth_config_update',
    'application.secret_issue',
    'application.secret_revoke',
  ])
  expect(items.every((item) => item.actor === '開發者')).toBe(true)
  for (const [label, prefix] of [
    ['撤銷 API Key', keyPrefix],
    ['發行 API Key', keyPrefix],
    ['作廢 Client Secret', secretPrefix],
    ['發行 Client Secret', secretPrefix],
  ]) {
    await expect(history.locator('li', { hasText: label })).toContainText(prefix)
  }
  await expect(history).not.toContainText(keyName)

  // 管理員在畫面停用應用並填入可辨識原因；同時驗證後台稽核紀錄篩選與 clientIp
  const suspendReason = '內部調查：王小明 0912-345-678 檢舉'
  const adminCtx = await browser.newContext()
  const adminPage = await adminCtx.newPage()
  const adminEmail = newEmail()
  await registerAndActivate(new MemberPage(adminPage), mailpit, adminEmail)
  promoteToAdmin(adminEmail)
  await login(new MemberPage(adminPage), adminEmail)
  const admin = new AdminPage(adminPage)
  await admin.gotoAppDetail(id)
  await admin.suspendApp(suspendReason)
  await expect(adminPage.getByText('已停用', { exact: true })).toBeVisible()

  await admin.gotoAuditLogs()
  await admin.searchLogs('application.secret_issue', id)
  // 等清單換成篩選後的內容，避免讀到查詢前的清單
  await expect
    .poll(async () => {
      const rows = await admin.getLogItems()
      return rows.length > 0 && rows.every((row) => row.includes('application.secret_issue'))
    })
    .toBe(true)
  const logItems = await admin.getLogItems()
  const netPrefix = process.env.AUTH_NET_PREFIX ?? '10.201.112'
  expect(logItems[0]).not.toMatch(new RegExp(`${netPrefix.replaceAll('.', '\\.')}\\.12(?!\\d)`))
  await adminCtx.close()

  // 開發者詳情頁顯示「平台停用應用程式」「平台管理員」，不含停用原因與管理員 Email
  const suspendedItems = await loadHistory(page, history, id, () => page.reload())
  expect(suspendedItems.filter((item) => item.actor === '平台管理員').map((item) => item.action)).toEqual(['application.suspend'])
  await expect(history.locator('li', { hasText: '平台停用應用程式' })).toContainText('平台管理員')
  await expect(history).not.toContainText(suspendReason)
  await expect(history).not.toContainText(adminEmail)

  // 驗證歷史分頁切換（攔截 API 回傳兩頁資料）
  await page.route(`**/api/v1/applications/${id}/activity-logs*`, async (route) => {
    const url = new URL(route.request().url())
    const pageNum = Number(url.searchParams.get('page') ?? '1')
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        total: 21,
        page: pageNum,
        pageSize: 20,
        items: [
          {
            id: pageNum === 1 ? 100 : 1,
            occurredAt: '2026-12-28T10:00:00Z',
            action: pageNum === 1 ? 'application.secret_issue' : 'application.oauth_config_update',
            summary: pageNum === 1 ? '第 1 頁紀錄' : '第 2 頁紀錄',
            actor: '開發者',
          },
        ],
      }),
    })
  })
  await page.reload()
  await dev.waitForDetailLoaded()
  await expect(history).toContainText('第 1 頁紀錄')
  await history.getByRole('button', { name: '下一頁' }).click()
  await expect(history).toContainText('第 2 頁紀錄')
  await history.getByRole('button', { name: '上一頁' }).click()
  await expect(history).toContainText('第 1 頁紀錄')
})
