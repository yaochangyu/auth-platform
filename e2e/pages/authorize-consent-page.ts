import type { Page } from '@playwright/test'

const AUTH_BASE = 'http://auth.1111.com.tw:8091'

export class AuthorizeConsentPage {
  constructor(readonly page: Page) {}

  gotoAuthorize(params: Record<string, string>) {
    const q = new URLSearchParams(params)
    return this.page.goto(`${AUTH_BASE}/connect/authorize?${q}`)
  }

  async login(account: string, password: string) {
    await this.page.locator('#email').fill(account)
    await this.page.locator('#password').fill(password)
    await this.page.getByRole('button', { name: '登入' }).click()
  }

  approveButton() {
    return this.page.getByRole('button', { name: '同意' })
  }

  scopeLabels() {
    return this.page.locator('form li label')
  }

  async setScope(scope: string, checked: boolean) {
    const box = this.page.locator(`#scope-${scope}`)
    if (checked) await box.check()
    else await box.uncheck()
  }

  approve() {
    return this.approveButton().click()
  }

  deny() {
    return this.page.getByRole('button', { name: '拒絕' }).click()
  }
}
