import { writeFileSync } from 'node:fs'
import { test } from '@playwright/test'

// 隔離防護（#205）的探針：isolation-guard.spec.ts 以子行程只執行本檔，藉記號檔判斷是否有測試被執行，並記錄瀏覽器啟動參數。
// 不可加入任何連線、瀏覽器（page）或 docker 操作：紅燈狀態下它會在沒有隔離設定時執行。
test('隔離防護探針', ({}, testInfo) => {
  const marker = process.env.E2E_GUARD_CANARY
  if (marker) writeFileSync(marker, JSON.stringify(testInfo.project.use.launchOptions?.args))
})
