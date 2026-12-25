import { test, expect } from '../support/test-fixtures'

const BASE = 'http://member.1111.com.tw:8080'

test('社群補填 Email 送出收到 202 後顯示統一收信提示與驗證碼欄位', async ({ page }) => {
  await page.route('**/api/v1/auth/external/complete', (route) =>
    route.fulfill({ status: 202, body: '' }),
  )

  await page.goto(
    `${BASE}/login?social=email-required&ticket=fake-ticket&returnUrl=${encodeURIComponent(`${BASE}/profile`)}`,
  )

  await expect(page.locator('#social-email')).toBeVisible()
  await page.locator('#social-email').fill('social-enum@example.com')
  await page.getByRole('button', { name: '寄送驗證碼' }).click()

  await expect(page.getByText('請到信箱收信，依信中說明完成下一步。')).toBeVisible()
  await expect(page.locator('#social-code')).toBeVisible()
})
