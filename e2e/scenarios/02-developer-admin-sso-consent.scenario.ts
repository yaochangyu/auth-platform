import { expect, test } from '../support/test-fixtures'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { DemoHubPage } from '../pages/demo-hub-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { PASSWORD, newEmail, newPhone, registerAndActivate, seedAdmin } from '../support/member-flow'
import { Director, saveScenarioVideo } from './director'

const MEMBER_BASE = 'http://member.1111.com.tw:8080'

async function loginViaSso(page: import('@playwright/test').Page, email: string) {
  await page.waitForURL(/\/login/)
  await page.locator('#email').fill(email)
  await page.locator('#password').fill(PASSWORD)
  await page.getByRole('button', { name: '登入' }).click()
}

test('S2：開發者申請應用、管理員審核上架與 DemoHub 第三方 SSO／授權同意全流程', async ({
  page,
  browser,
  mailpit,
}) => {
  const director = new Director(page, 'S2', 8, '開發者')
  await director.init()

  // 鏡頭外前置準備：建立開發者、管理員與會員三個已啟用帳號
  const devEmail = newEmail()
  const adminEmail = newEmail()
  const memberEmail = newEmail()

  const setupCtx = await browser.newContext()
  try {
    const setupMember = new MemberPage(await setupCtx.newPage())
    await seedAdmin(setupMember, mailpit)
    await registerAndActivate(setupMember, mailpit, adminEmail)
    promoteToAdmin(adminEmail)
    await registerAndActivate(setupMember, mailpit, devEmail)
    await registerAndActivate(setupMember, mailpit, memberEmail, newPhone())
  } finally {
    await setupCtx.close()
  }

  const dev = new DeveloperPage(page)
  const admin = new AdminPage(page)
  const demoHub = new DemoHubPage(page)
  const consent = new AuthorizeConsentPage(page)

  const suffix = Date.now().toString().slice(-6)
  const appName = `人才媒合平台 S2-${suffix}`
  const siteSlug = `talent-s2-${suffix}`
  const redirectUri = `${demoHub.baseUrl}/sites/${siteSlug}/callback`

  // 步驟 1：[開發者] 登入開發者後台、建立應用專案並申請會員資料欄位
  await director.step(1, '開發者', '登入開發者後台並申請應用專案與會員資料欄位')
  await dev.gotoNewApp()
  await loginViaSso(page, devEmail)
  await page.waitForURL(/\/apps\/new/)

  await dev.fillAppForm({
    name: appName,
    description: '示範第三方 OAuth 2.1 / OIDC 與逐欄授權同意流程',
    contactEmail: devEmail,
  })
  await page.locator('#sub-redirectUris').fill(redirectUri)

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

  await director.pause(1200)
  await dev.submitAppForm()
  await page.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
  const appId = page.url().split('/').pop()!
  await expect(page.getByText('待審核')).toBeVisible()
  await director.pause(1400)

  // 步驟 2：[管理員] 切換管理員登入管理後台，檢視欄位用途並核准上架
  await director.switchRole('管理員', '切換至管理員檢視申請欄位並核准上架')
  await director.step(2, '管理員', '檢視申請的會員資料欄位並核准應用上架')
  await admin.gotoAppDetail(appId)
  await loginViaSso(page, adminEmail)
  await page.waitForURL(new RegExp(`/applications/${appId}$`))

  const adminFieldSection = page.getByRole('region', { name: '申請的會員資料欄位' })
  await expect(adminFieldSection).toContainText('暱稱')
  await expect(adminFieldSection).toContainText('顯示您的公開暱稱')
  await expect(adminFieldSection).toContainText('手機號碼')
  await director.pause(1300)

  await admin.clickApprove()
  await expect(page.getByText('啟用中', { exact: true })).toBeVisible()
  await director.pause(1400)

  // 步驟 3：[開發者] 設定 Confidential OAuth Client 與雙金鑰平滑輪替
  await director.switchRole('開發者', '切回開發者設定 OAuth Client 與雙金鑰輪替')
  await director.step(3, '開發者', '設定 Confidential Client 並示範雙金鑰平滑輪替')
  await dev.gotoOAuth(appId)
  await loginViaSso(page, devEmail)
  await page.waitForURL(new RegExp(`/apps/${appId}/oauth$`))

  await dev.fillOAuthForm({
    redirectUri,
    clientType: 'Confidential',
    scopes: ['openid', 'profile', 'email', 'offline_access'],
  })
  await dev.submitOAuthForm()
  await expect(page.getByText('已儲存 OAuth 設定。')).toBeVisible()

  await dev.issueSecret()
  await expect(page.getByRole('alert')).toBeVisible()
  await director.pause(1200)
  await dev.dismissSecret()

  await dev.issueSecret()
  const clientSecret = await dev.getIssuedSecretText()
  const clientId = await dev.getClientId()
  await director.pause(1200)
  await dev.dismissSecret()

  // 作廢進入過渡期的舊金鑰，完成零停機輪替
  const expiringRow = page.locator('li', { hasText: '過渡期' })
  await expect(expiringRow).toBeVisible()
  await expiringRow.getByRole('button', { name: '作廢' }).click()
  await page.getByRole('alertdialog').getByRole('button', { name: '確定作廢' }).click()
  await expect(page.locator('li', { hasText: '已作廢' })).toBeVisible()
  await director.pause(1400)

  // 步驟 4：[開發者] 於 DemoHub 建立並串接第三方站台
  await director.step(4, '開發者', '於 DemoHub 建立並綁定第三方站台')
  await demoHub.gotoHub()
  await page.getByRole('button', { name: '新增站台' }).click()
  await page.getByRole('button', { name: '手動貼入 Client ID / Secret' }).click()
  await page.getByPlaceholder('例如 shop-c').fill(siteSlug)
  await page.getByPlaceholder('例如 C 線上書店').fill(appName)
  await page.getByPlaceholder('簡述此站台用途或要演示的授權情境').fill('S2 第三方 SSO 與逐欄授權同意展示')
  await page
    .locator('form label', { hasText: /^Client ID$/ })
    .locator('..')
    .locator('input')
    .fill(clientId)
  await page.getByPlaceholder('貼上開發者後台發行的 Secret').fill(clientSecret)
  await director.pause(1200)
  await page.locator('form').getByRole('button', { name: '建立站台' }).click()
  await expect(page.getByText(appName)).toBeVisible()
  await director.pause(1300)

  // 步驟 5：[會員] 前往 DemoHub 站台發起 Auth Platform SSO 登入
  await director.switchRole('會員', '切換至會員於 DemoHub 使用 Auth Platform SSO 登入')
  await director.step(5, '會員', '於 DemoHub 點擊使用 Auth Platform SSO 登入')
  await demoHub.gotoSite(siteSlug)
  await expect(page.getByText('尚未登入本站')).toBeVisible()
  await director.pause(1200)
  await demoHub.clickSsoLogin()

  await page.waitForURL(/\/login/)
  await consent.login(memberEmail, PASSWORD)
  await page.waitForURL(/\/oauth\/consent\?consent_id=.+/)

  // 步驟 6：[會員] 於授權同意畫面檢視使用目的、取消部分選填欄位並展示 UserInfo 與 OAuth Trace
  await director.step(6, '會員', '於授權同意畫面檢視目的並部分取消選填欄位')
  await expect(page.getByText('顯示您的公開暱稱')).toBeVisible()
  await expect(page.locator('#field-nickname')).toBeChecked()
  await expect(page.locator('#field-nickname')).toBeDisabled()
  await director.pause(1400)

  await page.locator('#field-education').uncheck()
  await page.locator('#field-phone_number').uncheck()
  await director.pause(1200)
  await consent.approve()

  await page.waitForURL(new RegExp(`/sites/${siteSlug}`))
  await expect(page.getByText('已透過 Auth Platform SSO 登入')).toBeVisible()
  await expect(page.getByText(memberEmail, { exact: true })).toBeVisible()
  await expect(page.getByText('OAuth 2.1 / OIDC 流程追蹤面板')).toBeVisible()
  const userInfoSection = page
    .locator('div', { has: page.locator('p', { hasText: '/connect/userinfo 原始回應' }) })
    .last()
  await userInfoSection.scrollIntoViewIfNeeded()
  await expect(userInfoSection).toBeVisible()
  await expect(userInfoSection).toContainText(memberEmail)
  await expect(userInfoSection).toContainText('nickname')
  await expect(userInfoSection).not.toContainText('education')
  await expect(userInfoSection).not.toContainText('phone_number')
  await director.pause(1800)

  // 步驟 7：[會員] 切換至 DemoHub 第二站（forum-b）體驗跨站免密 Silent SSO
  await director.step(7, '會員', '切換至 DemoHub 第二站 forum-b 體驗跨站 Silent SSO')
  await demoHub.gotoSite('forum-b')
  await expect(page.getByText('尚未登入本站')).toBeVisible()
  await director.pause(1200)
  await demoHub.clickSsoLogin()

  await page.waitForURL((url) => url.pathname.includes('/oauth/consent') || url.pathname === '/sites/forum-b')
  if (page.url().includes('/oauth/consent')) {
    await director.pause(1200)
    await consent.approve()
    await page.waitForURL(/\/sites\/forum-b/)
  }
  await expect(page.getByText('已透過 Auth Platform SSO 登入')).toBeVisible()
  await director.pause(1600)

  // 步驟 8：[會員] 回到會員中心「已連結的應用程式」個別收回選填欄位並解除連結
  await director.step(8, '會員', '於會員中心已連結的應用程式個別收回欄位並解除連結')
  await page.goto(`${MEMBER_BASE}/connected-apps`)
  await expect(page.getByRole('heading', { name: '已連結的應用程式' })).toBeVisible()
  await expect(page.getByText(appName)).toBeVisible()
  await director.pause(1300)

  const revokeEmailBtn = page.getByRole('button', { name: '收回 Email' })
  await expect(revokeEmailBtn).toBeVisible()
  await revokeEmailBtn.click()
  await expect(revokeEmailBtn).toBeHidden()
  await director.pause(1300)

  const appCard = page.getByRole('listitem').filter({ hasText: appName })
  await appCard.getByRole('button', { name: '解除連結' }).click()
  await page.getByRole('alertdialog').getByRole('button', { name: '確定解除' }).click()
  await expect(page.getByText(appName)).toHaveCount(0)
  await director.pause(1400)

  await saveScenarioVideo(page, '02-developer-admin-sso-consent.webm')
})
