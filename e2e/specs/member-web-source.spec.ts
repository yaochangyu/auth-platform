import { readdirSync } from 'node:fs'
import path from 'node:path'
import { test, expect } from '@playwright/test'

// #108：src 內殘留的編譯 .js 會在 Vite 解析無副檔名 import 時蓋掉同名 .ts（不需啟動服務即可執行）
test('member-web src 不含編譯產物 .js', () => {
  const src = path.resolve(__dirname, '../../apps/member-web/src')
  const js = readdirSync(src, { recursive: true, encoding: 'utf8' }).filter((f) => f.endsWith('.js'))
  expect(js).toEqual([])
})
