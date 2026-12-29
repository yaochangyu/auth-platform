import { defineConfig } from '@playwright/test'
import { assertIsolation, e2ePort } from './e2e/support/isolation-guard'

// 所有入口（含 --list、--ui）都先載入本檔，缺隔離設定即在送出請求前中止
assertIsolation(process.env)

// 隔離 compose 專案改用其他主機埠時，只改連線目標，頁面 origin（issuer、回呼網址、Cookie）維持原樣
const portMappings = [
  ['member.1111.com.tw:8080', e2ePort('E2E_MEMBER_PORT')],
  ['auth.1111.com.tw:8091', e2ePort('E2E_AUTH_PORT')],
  ['developer.1111.com.tw:8092', e2ePort('E2E_DEVELOPER_PORT')],
  ['admin.1111.com.tw:8093', e2ePort('E2E_ADMIN_PORT')],
].map(([origin, port]) => `MAP ${origin} 127.0.0.1:${port}`)

export default defineConfig({
  testDir: './e2e/specs',
  fullyParallel: true,
  workers: 4,
  timeout: 90_000,
  expect: {
    timeout: 15_000,
  },
  // JSON 供 scripts/tickets/check-scenarios.sh 核對情境有執行
  reporter: [['list'], ['html', { open: 'never' }], ['json', { outputFile: 'test-results/results.json' }]],
  use: {
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
    launchOptions: {
      args: [
        `--host-resolver-rules=${[...portMappings, 'MAP *.1111.com.tw 127.0.0.1', 'MAP example.com ~NOTFOUND'].join(',')}`,
        // PKCE 需要 crypto.subtle，僅限 secure context；本機 http 網域須明確視為安全來源
        '--unsafely-treat-insecure-origin-as-secure=http://developer.1111.com.tw:8092,http://admin.1111.com.tw:8093',
      ],
    },
  },
  projects: [{ name: 'chromium', use: { browserName: 'chromium', channel: 'chromium' } }],
})
