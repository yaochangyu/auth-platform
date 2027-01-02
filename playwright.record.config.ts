import { defineConfig } from '@playwright/test'
import { assertRecordIsolation, e2ePort } from './e2e/support/isolation-guard'

// 所有入口（含 --list）都先檢查錄影隔離設定，缺漏或撞主環境埠即在送出請求前中止
assertRecordIsolation(process.env)

const portMappings = [
  ['member.1111.com.tw:8080', e2ePort('E2E_MEMBER_PORT')],
  ['auth.1111.com.tw:8091', e2ePort('E2E_AUTH_PORT')],
  ['developer.1111.com.tw:8092', e2ePort('E2E_DEVELOPER_PORT')],
  ['admin.1111.com.tw:8093', e2ePort('E2E_ADMIN_PORT')],
  ...(process.env.E2E_MOCK_OIDC_PORT ? [['mock-oidc.1111.com.tw:8094', process.env.E2E_MOCK_OIDC_PORT]] : []),
].map(([origin, port]) => `MAP ${origin} 127.0.0.1:${port}`)

export default defineConfig({
  testDir: './e2e/scenarios',
  testMatch: /.*\.scenario\.ts/,
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 180_000,
  expect: {
    timeout: 15_000,
  },
  reporter: [['list']],
  use: {
    viewport: { width: 1280, height: 720 },
    video: { mode: 'on', size: { width: 1280, height: 720 } },
    trace: 'off',
    screenshot: 'off',
    launchOptions: {
      slowMo: 120,
      args: [
        `--host-resolver-rules=${[...portMappings, 'MAP *.1111.com.tw 127.0.0.1', 'MAP example.com ~NOTFOUND'].join(',')}`,
        '--unsafely-treat-insecure-origin-as-secure=http://member.1111.com.tw:8080,http://developer.1111.com.tw:8092,http://admin.1111.com.tw:8093',
      ],
    },
  },
  projects: [{ name: 'chromium', use: { browserName: 'chromium', channel: 'chromium' } }],
})
