import { test as base } from '@playwright/test'
import { MailpitClient } from './mailpit-client'
import { SmspitClient } from './smspit-client'

export const test = base.extend<{ mailpit: MailpitClient; smspit: SmspitClient }>({
  // identity-api 只信任前端 nginx 附加的最後一段 X-Forwarded-For，這個假 IP 不會改變限流分區；
  // e2e 避免 429 靠 docker-compose.e2e.yml 放寬上限。
  extraHTTPHeaders: async ({}, use) => {
    const n = () => Math.floor(Math.random() * 254) + 1
    await use({ 'X-Forwarded-For': `10.${n()}.${n()}.${n()}` })
  },
  mailpit: async ({}, use) => use(new MailpitClient()),
  smspit: async ({}, use) => use(new SmspitClient()),
})
export { expect } from '@playwright/test'
