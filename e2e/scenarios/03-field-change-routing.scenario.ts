import { test, expect } from '../support/test-fixtures'
import { AdminPage } from '../pages/admin-page'
import { AuthorizeConsentPage } from '../pages/authorize-consent-page'
import { DemoHubPage } from '../pages/demo-hub-page'
import { DeveloperPage } from '../pages/developer-page'
import { MemberPage } from '../pages/member-page'
import { promoteToAdmin } from '../support/db-helper'
import { PASSWORD, login, newEmail, registerAndActivate, seedAdmin } from '../support/member-flow'
import { Director, saveScenarioVideo } from './director'

const MEMBER_BASE = 'http://member.1111.com.tw:8080'

test('S3：上線後欄位變更分流', async ({ page, browser, mailpit }) => {
  const director = new Director(page, 'S3', 5, '開發者')
  await director.init()

  const devEmail = newEmail()
  const adminEmail = newEmail()
  const userEmail = newEmail()
  const slug = `s3-routing-${Date.now()}`
  const appName = `S3 欄位變更分流示範 ${Date.now()}`
  const demoHub = new DemoHubPage(page)
  const redirectUri = `${demoHub.baseUrl}/sites/${slug}/callback`

  let appId = ''
  let clientId = ''
  let clientSecret = ''

  // 鏡頭外前置準備（不錄影）：建立管理員、開發者、會員（設定生日）、核准應用並完成首次授權
  const setupCtx = await browser.newContext()
  try {
    const setupPage = await setupCtx.newPage()
    const setupMember = new MemberPage(setupPage)
    await seedAdmin(setupMember, mailpit)

    await registerAndActivate(setupMember, mailpit, adminEmail)
    promoteToAdmin(adminEmail)

    await registerAndActivate(setupMember, mailpit, devEmail)
    await login(setupMember, devEmail)

    const devSetup = new DeveloperPage(setupPage)
    await devSetup.gotoNewApp()
    await devSetup.fillAppForm({
      name: appName,
      description: '上線後欄位變更分流與重同意示範應用',
      contactEmail: devEmail,
    })

    const setupFieldSection = setupPage.getByRole('region', { name: '會員資料欄位授權' })
    await setupFieldSection.getByRole('checkbox', { name: '暱稱', exact: true }).check()
    await setupFieldSection.getByLabel('暱稱 設為必要欄位').check()
    await setupFieldSection.getByLabel('暱稱 使用目的').fill('顯示您的公開暱稱')
    await setupFieldSection.getByRole('checkbox', { name: 'Email', exact: true }).check()
    await setupFieldSection.getByLabel('Email 使用目的').fill('寄送系統通知信')
    await setupFieldSection.getByRole('checkbox', { name: '學歷', exact: true }).check()
    await setupFieldSection.getByLabel('學歷 使用目的').fill('提供個人化內容推薦')
    await devSetup.submitAppForm()
    await setupPage.waitForURL(/\/apps\/[0-9a-f-]{36}$/)
    appId = setupPage.url().split('/').pop()!

    // 管理員核准應用上架
    const adminCtx = await browser.newContext()
    try {
      const adminSetupPage = await adminCtx.newPage()
      await login(new MemberPage(adminSetupPage), adminEmail)
      const adminSetup = new AdminPage(adminSetupPage)
      await adminSetup.gotoAppDetail(appId)
      await adminSetup.clickApprove()
      await expect(adminSetupPage.getByText('啟用中', { exact: true })).toBeVisible()
    } finally {
      await adminCtx.close()
    }

    // 開發者設定 OAuth Client 並發行 Secret，註冊至 DemoHub
    await devSetup.gotoOAuth(appId)
    await devSetup.fillOAuthForm({
      redirectUri,
      clientType: 'Confidential',
      scopes: ['openid', 'profile', 'email'],
    })
    await devSetup.submitOAuthForm()
    await expect(setupPage.getByText('已儲存 OAuth 設定。')).toBeVisible()
    await devSetup.issueSecret()
    clientSecret = await devSetup.getIssuedSecretText()
    clientId = await devSetup.getClientId()

    const siteRes = await setupPage.request.post(`${demoHub.baseUrl}/api/demo/sites`, {
      data: {
        slug,
        name: 'S3 示範站台',
        description: '驗證上線後欄位變更分流與重新授權同意',
        accentColor: '#2563eb',
        clientId,
        clientSecret,
        defaultScopes: ['openid', 'profile', 'email'],
      },
    })
    expect(siteRes.ok()).toBe(true)

    // 會員完成註冊、補填生日並於 DemoHub 完成首次授權
    const userCtx = await browser.newContext()
    try {
      const userPage = await userCtx.newPage()
      const userMember = new MemberPage(userPage)
      await registerAndActivate(userMember, mailpit, userEmail)
      await login(userMember, userEmail)
      const birthdayRes = await userMember.api('PATCH', '/api/v1/member/profile', { birthday: '1995-05-20' })
      expect(birthdayRes.status).toBe(200)

      const userHub = new DemoHubPage(userPage)
      await userHub.gotoSite(slug)
      await userHub.clickSsoLogin()
      await expect(userPage).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
      await new AuthorizeConsentPage(userPage).approve()
      await expect(userPage).toHaveURL(new RegExp(`/sites/${slug}$`))
      await expect(userPage.getByText('已透過 Auth Platform SSO 登入')).toBeVisible()
    } finally {
      await userCtx.close()
    }
  } finally {
    await setupCtx.close()
  }

  // 步驟 1：開發者新增必要欄位（生日）並送出重審
  await director.step(1, '開發者', '新增必要欄位（生日）並送出重審')
  const member = new MemberPage(page)
  const dev = new DeveloperPage(page)
  await login(member, devEmail)
  await dev.gotoAppDetail(appId)
  await dev.waitForDetailLoaded()

  const devFieldSection = page.getByRole('region', { name: '會員資料欄位授權' })
  await devFieldSection.getByRole('checkbox', { name: '生日', exact: true }).check()
  await devFieldSection.getByLabel('生日 設為必要欄位').check()
  await devFieldSection.getByLabel('生日 使用目的').fill('驗證法定年齡')
  await director.pause(1200)
  await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
  await expect(page.getByText('欄位變更待審核')).toBeVisible()
  await director.pause(1500)

  // 步驟 2：會員於審核期間在 DemoHub 執行 Silent SSO，仍照原核准設定通過
  await director.switchRole('會員', '審核期間於 DemoHub 執行 Silent SSO（照原設定通過）')
  await director.step(2, '會員', '審核期間於 DemoHub 執行 Silent SSO（照原設定通過）')
  await demoHub.gotoSite(slug)
  await demoHub.clickSsoLogin()
  const consent = new AuthorizeConsentPage(page)
  await consent.login(userEmail, PASSWORD)
  await expect(page).toHaveURL(new RegExp(`/sites/${slug}$`))
  await expect(page.getByText('已透過 Auth Platform SSO 登入')).toBeVisible()
  await director.pause(1500)

  // 步驟 3：管理員於管理後台核准待審欄位變更
  await director.switchRole('管理員', '核准待審欄位變更（新增必要欄位：生日）')
  await director.step(3, '管理員', '核准待審欄位變更（新增必要欄位：生日）')
  await login(member, adminEmail)
  const admin = new AdminPage(page)
  await admin.gotoAppDetail(appId)
  const changeSection = page.getByRole('region', { name: '待審欄位變更' })
  await expect(changeSection).toBeVisible()
  await expect(changeSection).toContainText('生日')
  await director.pause(1300)
  await changeSection.getByRole('button', { name: '核准欄位變更' }).click()
  await expect(changeSection).toHaveCount(0)
  await director.pause(1400)

  // 步驟 4：會員再次登入觸發重新授權同意（先拒絕保留原授權，再同意取得新欄位）
  await director.switchRole('會員', '重新授權同意：先拒絕中止登入，再同意取得新欄位')
  await director.step(4, '會員', '重新授權同意：先拒絕中止登入，再同意取得新欄位')
  await demoHub.gotoSite(slug)
  await demoHub.clickSsoLogin()
  await consent.login(userEmail, PASSWORD)
  await expect(page).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
  await expect(page.getByText('驗證法定年齡')).toBeVisible()
  await director.pause(1400)

  // 先示範拒絕：中止本次登入並回到 DemoHub 顯示未登入／授權失敗
  await consent.deny()
  await expect(page).toHaveURL(new RegExp(`/sites/${slug}$`))
  await expect(page.getByText('尚未登入本站')).toBeVisible()
  await director.pause(1400)

  // 驗證既有授權在 Auth 會員中心仍保留（未因拒絕新欄位而撤銷）
  await page.goto(`${MEMBER_BASE}/connected-apps`)
  await expect(page.getByRole('heading', { name: '已連結的應用程式' })).toBeVisible()
  await expect(page.getByText(appName)).toBeVisible()
  await director.pause(1200)

  // 再次前往 DemoHub 登入並點選同意取得新欄位
  await demoHub.gotoSite(slug)
  await demoHub.clickSsoLogin()
  await expect(page).toHaveURL(/\/oauth\/consent\?consent_id=.+/)
  await director.pause(1200)
  await consent.approve()
  await expect(page).toHaveURL(new RegExp(`/sites/${slug}$`))
  await expect(page.getByText('已透過 Auth Platform SSO 登入')).toBeVisible()
  await director.pause(1600)

  // 步驟 5：開發者移除選填欄位（學歷），立即生效不須重審
  await director.switchRole('開發者', '移除選填欄位（學歷），立即生效不須重審')
  await director.step(5, '開發者', '移除選填欄位（學歷），立即生效不須重審')
  await login(member, devEmail)
  await dev.gotoAppDetail(appId)
  await dev.waitForDetailLoaded()
  await devFieldSection.getByRole('checkbox', { name: '學歷', exact: true }).uncheck()
  await director.pause(1200)
  await devFieldSection.getByRole('button', { name: '儲存欄位設定' }).click()
  await expect(page.getByText('已更新欄位設定。')).toBeVisible()
  await expect(page.getByText('欄位變更待審核')).toHaveCount(0)
  await director.pause(1500)

  await saveScenarioVideo(page, '03-field-change-routing.webm')
})
