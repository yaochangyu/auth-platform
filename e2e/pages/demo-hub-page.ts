import type { Page } from '@playwright/test'

/** 供 S2、S3、S5 錄影劇本共用的 DemoHub Page Object */
export class DemoHubPage {
  readonly baseUrl: string

  constructor(readonly page: Page) {
    const port = process.env.E2E_DEMO_HUB_PORT?.trim()
    if (!port) throw new Error('缺少 E2E_DEMO_HUB_PORT')
    this.baseUrl = `http://127.0.0.1:${port}`
  }

  gotoHub() {
    return this.page.goto(`${this.baseUrl}/`)
  }

  gotoSite(slug: string) {
    return this.page.goto(`${this.baseUrl}/sites/${slug}`)
  }

  clickSsoLogin() {
    return this.page.getByRole('button', { name: /使用.*登入|SSO 登入|登入/ }).first().click()
  }
}
