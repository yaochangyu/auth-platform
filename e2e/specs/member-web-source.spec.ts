import { readdirSync, readFileSync } from 'node:fs'
import path from 'node:path'
import { test, expect } from '@playwright/test'

// #108：src 內殘留的編譯 .js 會在 Vite 解析無副檔名 import 時蓋掉同名 .ts（不需啟動服務即可執行）
test('member-web src 不含編譯產物 .js', () => {
  const src = path.resolve(__dirname, '../../apps/member-web/src')
  const js = readdirSync(src, { recursive: true, encoding: 'utf8' }).filter((f) => f.endsWith('.js'))
  expect(js).toEqual([])
})

// #153：抽出共用 apiFetch，取代覆寫 window.fetch，消除業務程式碼裸 fetch；#194：改由 lib/connectionError.ts 統一呼叫 fetch
test('member-web 不覆寫 window.fetch 且業務程式碼不直接呼叫裸 fetch', () => {
  const src = path.resolve(__dirname, '../../apps/member-web/src')
  const files = readdirSync(src, { recursive: true, encoding: 'utf8' }).filter(
    (f) => f.endsWith('.ts') || f.endsWith('.vue'),
  )

  const overwritesFetch: string[] = []
  const rawFetchFiles: string[] = []

  for (const file of files) {
    const normalized = file.replaceAll('\\', '/')
    const content = readFileSync(path.join(src, file), 'utf8').replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '')
    if (/(?:window|globalThis)\.fetch\s*=/.test(content)) {
      overwritesFetch.push(normalized)
    }
    if (/(?<![.\w])fetch\s*\(/.test(content)) {
      rawFetchFiles.push(normalized)
    }
  }

  expect(overwritesFetch).toEqual([])
  expect(rawFetchFiles).toEqual(['lib/connectionError.ts'])
})
