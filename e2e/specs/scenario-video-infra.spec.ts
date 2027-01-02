import { execFileSync, spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { pathToFileURL } from 'node:url'
import { CORE_SCHEMA, Schema, load as parseYaml, mapTag, seqTag, strTag } from 'js-yaml'
import { expect, test } from '@playwright/test'

// #232：隔離錄影環境（含 DemoHub）、錄影組態、離線展示頁與 S1 劇本驗收測試。
// 隔離防護與組態驗證不需啟動容器，透過 network-tripwire.cjs 確保未送出任何網路或 docker 請求。

const ROOT = resolve(__dirname, '../..')
const TRIPWIRE = join(ROOT, 'e2e/support/network-tripwire.cjs')
const RECORD_CONFIG = 'playwright.record.config.ts'

const BASE_PORT_VARS = [
  'E2E_MEMBER_PORT',
  'E2E_AUTH_PORT',
  'E2E_DEVELOPER_PORT',
  'E2E_ADMIN_PORT',
  'E2E_MAILPIT_PORT',
  'E2E_SMSPIT_PORT',
] as const

const COMPOSE_SCHEMA = new Schema([
  ...CORE_SCHEMA.tags,
  ...(['!override', '!reset'] as const).flatMap((tagName) => [
    { ...seqTag, tagName },
    { ...mapTag, tagName },
    { ...strTag, tagName },
  ]),
])

type Env = Record<string, string>

const COMPLETE_RECORD_ENV: Env = {
  E2E_COMPOSE_PROJECT: 'auth-e2e-232-guard',
  E2E_MEMBER_PORT: '23200',
  E2E_AUTH_PORT: '23201',
  E2E_DEVELOPER_PORT: '23202',
  E2E_ADMIN_PORT: '23203',
  E2E_MAILPIT_PORT: '23204',
  E2E_SMSPIT_PORT: '23205',
  E2E_DEMO_HUB_PORT: '23206',
}

function runRecordList(isolation: Env) {
  const dir = mkdtempSync(join(tmpdir(), 'e2e-232-'))
  const netlog = join(dir, 'netlog')
  const inherited = Object.fromEntries(
    Object.entries(process.env).filter(([key]) => !/^(E2E_|TEST_|PW_|PWTEST_|FORCE_COLOR$|NODE_OPTIONS$)/.test(key)),
  )
  const proc = spawn(
    'npx',
    ['--no-install', 'playwright', 'test', `--config=${RECORD_CONFIG}`, '--list', `--output=${join(dir, 'results')}`],
    {
      cwd: ROOT,
      env: {
        ...inherited,
        ...isolation,
        npm_config_update_notifier: 'false',
        NODE_OPTIONS: `--require=${TRIPWIRE}`,
        E2E_GUARD_NETLOG: netlog,
      },
      detached: true,
    },
  )

  let output = ''
  proc.stdout.on('data', (chunk) => { output += chunk })
  proc.stderr.on('data', (chunk) => { output += chunk })

  const exit = new Promise<number | null>((done) => proc.on('close', done))
  const kill = () => {
    if (proc.exitCode === null && proc.signalCode === null) process.kill(-proc.pid!, 'SIGKILL')
  }

  return new Promise<{ code: number | null; output: string; requests: string }>((resolveResult) => {
    const timer = setTimeout(kill, 30_000)
    exit.then((code) => {
      clearTimeout(timer)
      const requests = existsSync(netlog) ? readFileSync(netlog, 'utf8').trim() : ''
      rmSync(dir, { recursive: true, force: true })
      resolveResult({ code, output, requests })
    })
  })
}

/** 只看錯誤訊息本身：過濾 Playwright 原始碼框與堆疊，避免假陽性 */
const messageOf = (output: string) =>
  output.split('\n').filter((line) => !/^\s*(>?\s*\d+\s*\||\||at )/.test(line)).join('\n')

async function expectRecordAborted(isolation: Env, expectedVars: string[]) {
  const result = await runRecordList(isolation)
  expect(result.code, `應中止且結束碼非 0；輸出：\n${result.output}`).not.toBe(0)
  expect(result.code, '應自行中止，而非逾時被砍').not.toBeNull()
  expect(result.requests, '隔離防護中止前不應送出任何請求').toBe('')
  const message = messageOf(result.output)
  for (const name of expectedVars) {
    expect(message, `錯誤訊息應指出 ${name}`).toContain(name)
  }
}

test.describe('單號環境腳本擴充（E2E_DEMO_HUB_PORT）', () => {
  test('scripts/tickets/env.sh 輸出不重疊且非 8094 的 E2E_DEMO_HUB_PORT', () => {
    const stdout = execFileSync('bash', ['scripts/tickets/env.sh', '232'], { cwd: ROOT, encoding: 'utf8' })
    const vars = new Map<string, string>()
    for (const match of stdout.matchAll(/^export ([A-Z0-9_]+)=(.+)$/gm)) {
      vars.set(match[1], match[2].trim())
    }

    const demoHubPort = vars.get('E2E_DEMO_HUB_PORT')
    expect(demoHubPort, 'env.sh 須輸出 E2E_DEMO_HUB_PORT').toBeTruthy()
    expect(demoHubPort).toMatch(/^\d+$/)
    expect(Number(demoHubPort)).toBeGreaterThanOrEqual(1)
    expect(Number(demoHubPort)).toBeLessThanOrEqual(65535)
    expect(Number(demoHubPort)).not.toBe(8094)

    const existingPorts = BASE_PORT_VARS.map((name) => vars.get(name))
    expect(existingPorts).not.toContain(demoHubPort)
  })
})

test.describe('錄影設定隔離防護（playwright.record.config.ts）', () => {
  test('設定檔存在並納入 tsconfig.e2e.json', () => {
    expect(existsSync(join(ROOT, RECORD_CONFIG)), `缺少 ${RECORD_CONFIG}`).toBe(true)
    const tsconfig = JSON.parse(readFileSync(join(ROOT, 'tsconfig.e2e.json'), 'utf8')) as { include?: string[] }
    expect(tsconfig.include ?? []).toContain(RECORD_CONFIG)
  })

  test('既有隔離防護生效：缺 E2E_COMPOSE_PROJECT 或既有埠設為主環境預設埠時中止', async () => {
    const withoutProject = { ...COMPLETE_RECORD_ENV }
    delete withoutProject.E2E_COMPOSE_PROJECT
    await expectRecordAborted(withoutProject, ['E2E_COMPOSE_PROJECT'])
    await expectRecordAborted({ ...COMPLETE_RECORD_ENV, E2E_MEMBER_PORT: '8080' }, ['E2E_MEMBER_PORT'])
  })

  test('缺少或空白 E2E_DEMO_HUB_PORT 時中止並報錯', async () => {
    const env = { ...COMPLETE_RECORD_ENV }
    delete env.E2E_DEMO_HUB_PORT
    await expectRecordAborted(env, ['E2E_DEMO_HUB_PORT'])
    await expectRecordAborted({ ...COMPLETE_RECORD_ENV, E2E_DEMO_HUB_PORT: '' }, ['E2E_DEMO_HUB_PORT'])
    await expectRecordAborted({ ...COMPLETE_RECORD_ENV, E2E_DEMO_HUB_PORT: '   ' }, ['E2E_DEMO_HUB_PORT'])
  })

  test('E2E_DEMO_HUB_PORT 等於主環境預設埠 8094 時中止', async () => {
    await expectRecordAborted({ ...COMPLETE_RECORD_ENV, E2E_DEMO_HUB_PORT: '8094' }, ['E2E_DEMO_HUB_PORT'])
    await expectRecordAborted({ ...COMPLETE_RECORD_ENV, E2E_DEMO_HUB_PORT: '08094' }, ['E2E_DEMO_HUB_PORT'])
  })

  test('E2E_DEMO_HUB_PORT 為無效埠號時中止', async () => {
    for (const invalid of ['abc', '0', '65536', '-1']) {
      await expectRecordAborted({ ...COMPLETE_RECORD_ENV, E2E_DEMO_HUB_PORT: invalid }, ['E2E_DEMO_HUB_PORT'])
    }
  })

  test('E2E_DEMO_HUB_PORT 與既有 E2E_*_PORT 重複時中止', async () => {
    for (const other of BASE_PORT_VARS) {
      await expectRecordAborted(
        { ...COMPLETE_RECORD_ENV, E2E_DEMO_HUB_PORT: COMPLETE_RECORD_ENV[other] },
        ['E2E_DEMO_HUB_PORT', other],
      )
    }
  })

  test('設定完整時 --list 成功列出 S1 劇本且不送出請求', async () => {
    const result = await runRecordList(COMPLETE_RECORD_ENV)
    expect(result.code, `輸出：\n${result.output}`).toBe(0)
    expect(result.requests).toBe('')
    expect(result.output).toContain('01-member-lifecycle')
  })
})

test.describe('隔離錄影編排、指令與展示頁契約', () => {
  test('docker-compose.record.yml 疊加 demo-hub 與 identity-api 種子設定', () => {
    const composePath = join(ROOT, 'docker-compose.record.yml')
    expect(existsSync(composePath), '缺少 docker-compose.record.yml').toBe(true)

    const raw = readFileSync(composePath, 'utf8')
    const doc = parseYaml(raw, { schema: COMPOSE_SCHEMA }) as {
      services?: {
        'demo-hub'?: { ports?: unknown[] }
        'identity-api'?: { environment?: Record<string, string> | string[] }
      }
    }

    expect(doc.services?.['demo-hub'], '須定義 demo-hub 服務').toBeTruthy()
    const portsText = JSON.stringify(doc.services?.['demo-hub']?.ports ?? [])
    expect(portsText).toContain('127.0.0.1:')
    expect(portsText).toContain('E2E_DEMO_HUB_PORT')

    expect(doc.services?.['identity-api'], '須為 identity-api 補齊 demo 用戶端設定').toBeTruthy()
    const identityEnvText = JSON.stringify(doc.services?.['identity-api']?.environment ?? {})
    expect(identityEnvText).toContain('demo-hub')
    expect(identityEnvText).toContain('demo-shop-a')
    expect(identityEnvText).toContain('demo-forum-b')
    expect(identityEnvText).toContain('E2E_DEMO_HUB_PORT')
  })

  test('playwright.record.config.ts 符合錄影品質與節奏規格', async () => {
    const configPath = join(ROOT, RECORD_CONFIG)
    expect(existsSync(configPath), `缺少 ${RECORD_CONFIG}`).toBe(true)

    const prev = { ...process.env }
    Object.assign(process.env, COMPLETE_RECORD_ENV)
    try {
      const raw = await import(`${pathToFileURL(configPath).href}?t=${Date.now()}`) as {
        default: {
          default?: Record<string, unknown>
          workers?: number
          retries?: number
          timeout?: number
          use?: {
            viewport?: { width: number; height: number }
            launchOptions?: { slowMo?: number }
            video?: string | { mode?: string; size?: { width: number; height: number } }
          }
        }
      }
      const cfg = (raw.default?.default ?? raw.default) as typeof raw.default
      expect(cfg.workers).toBe(1)
      expect(cfg.retries).toBe(0)
      expect(cfg.timeout).toBe(180_000)
      expect(cfg.use?.viewport).toEqual({ width: 1280, height: 720 })
      expect(cfg.use?.launchOptions?.slowMo).toBe(120)
      expect(cfg.use?.video).toEqual({ mode: 'on', size: { width: 1280, height: 720 } })
    } finally {
      for (const key of Object.keys(COMPLETE_RECORD_ENV)) {
        if (prev[key] === undefined) delete process.env[key]
        else process.env[key] = prev[key]
      }
    }
  })

  test('.gitignore 忽略 artifacts/scenario-videos/ 且 package.json 定義 record:scenarios 與 record:index', () => {
    const gitignore = readFileSync(join(ROOT, '.gitignore'), 'utf8')
    expect(gitignore).toContain('artifacts/scenario-videos/')

    const pkg = JSON.parse(readFileSync(join(ROOT, 'package.json'), 'utf8')) as { scripts?: Record<string, string> }
    expect(pkg.scripts?.['record:scenarios']).toBeTruthy()
    expect(pkg.scripts?.['record:index']).toBeTruthy()
  })

  test('離線展示頁於暫存目錄正確產出 index.html（S1 已錄製、S2～S6 尚未錄製、無外部依賴）', () => {
    const pkg = JSON.parse(readFileSync(join(ROOT, 'package.json'), 'utf8')) as { scripts?: Record<string, string> }
    expect(pkg.scripts?.['record:index'], 'package.json 須定義 record:index').toBeTruthy()

    const outDir = mkdtempSync(join(tmpdir(), 'e2e-232-index-'))
    try {
      // 僅放入 S1 假影片，驗證 S1 標示「已錄製」且 S2～S6 標示「尚未錄製」
      writeFileSync(join(outDir, '01-member-lifecycle.webm'), 'dummy')
      execFileSync('npm', ['run', '--silent', 'record:index', '--', outDir], { cwd: ROOT, encoding: 'utf8' })

      const indexPath = join(outDir, 'index.html')
      expect(existsSync(indexPath), '須產出 index.html').toBe(true)

      const html = readFileSync(indexPath, 'utf8')
      expect(html).not.toMatch(/<(script|link)[^>]+(src|href)=["']https?:\/\//i)
      expect(html).toContain('<video')

      for (const id of ['S1', 'S2', 'S3', 'S4', 'S5', 'S6']) {
        expect(html).toContain(id)
      }
      // 切分 S1～S6 區段確認狀態各自正確
      const s1Start = html.indexOf('S1')
      const s2Start = html.indexOf('S2')
      expect(s1Start).toBeGreaterThan(-1)
      expect(s2Start).toBeGreaterThan(s1Start)
      expect(html.slice(s1Start, s2Start)).toContain('已錄製')
      expect(html.slice(s1Start, s2Start)).not.toContain('尚未錄製')
      expect(html.slice(s2Start)).toContain('尚未錄製')
    } finally {
      rmSync(outDir, { recursive: true, force: true })
    }
  })
})

test.describe('S2 開發者、管理員與 DemoHub SSO／授權同意劇本契約（#234）', () => {
  test('playwright.record.config.ts --list 包含 02-developer-admin-sso-consent 且不送出請求', async () => {
    const result = await runRecordList(COMPLETE_RECORD_ENV)
    expect(result.code, `輸出：\n${result.output}`).toBe(0)
    expect(result.requests).toBe('')
    expect(result.output).toContain('02-developer-admin-sso-consent')
  })

  test('離線展示頁於 S2 影片存在時正確顯示 S2 已錄製且綁定檔案', () => {
    const outDir = mkdtempSync(join(tmpdir(), 'e2e-234-index-'))
    try {
      writeFileSync(join(outDir, '02-developer-admin-sso-consent.webm'), 'dummy')
      execFileSync('npm', ['run', '--silent', 'record:index', '--', outDir], { cwd: ROOT, encoding: 'utf8' })

      const html = readFileSync(join(outDir, 'index.html'), 'utf8')
      const s2Start = html.indexOf('data-scenario="S2"')
      const s3Start = html.indexOf('data-scenario="S3"')
      expect(s2Start).toBeGreaterThan(-1)
      expect(s3Start).toBeGreaterThan(s2Start)

      const s2Section = html.slice(s2Start, s3Start)
      expect(s2Section).toContain('已錄製')
      expect(s2Section).toContain('./02-developer-admin-sso-consent.webm')
      expect(s2Section).not.toContain('尚未錄製')
      expect(html.slice(s3Start)).toContain('尚未錄製')
    } finally {
      rmSync(outDir, { recursive: true, force: true })
    }
  })
})

test.describe('S3／S4 場景劇本檢核（#233）', () => {
  test('playwright.record.config.ts --list 包含 S3（03-field-change-routing）與 S4（04-member-security-and-sessions）', async () => {
    const result = await runRecordList(COMPLETE_RECORD_ENV)
    expect(result.code, `輸出：\n${result.output}`).toBe(0)
    expect(result.requests).toBe('')
    expect(result.output).toContain('03-field-change-routing')
    expect(result.output).toContain('04-member-security-and-sessions')
  })

  test('S3 與 S4 劇本檔案存在且使用 Director 與 saveScenarioVideo 輸出對應 .webm', () => {
    const scenarios = [
      { file: 'e2e/scenarios/03-field-change-routing.scenario.ts', webm: '03-field-change-routing.webm', id: 'S3' },
      {
        file: 'e2e/scenarios/04-member-security-and-sessions.scenario.ts',
        webm: '04-member-security-and-sessions.webm',
        id: 'S4',
      },
    ]

    for (const s of scenarios) {
      const fullPath = join(ROOT, s.file)
      expect(existsSync(fullPath), `缺少 ${s.file}`).toBe(true)
      const content = readFileSync(fullPath, 'utf8')
      expect(content).toContain(`new Director(page, '${s.id}'`)
      expect(content).toContain(`saveScenarioVideo(page, '${s.webm}')`)
    }
  })
})

test.describe('全套場景影片整合、README 操作手冊與手動錄影工作流（#236）', () => {
  const ALL_SCENARIOS = [
    { id: 'S1', name: '01-member-lifecycle', file: '01-member-lifecycle.webm' },
    { id: 'S2', name: '02-developer-admin-sso-consent', file: '02-developer-admin-sso-consent.webm' },
    { id: 'S3', name: '03-field-change-routing', file: '03-field-change-routing.webm' },
    { id: 'S4', name: '04-member-security-and-sessions', file: '04-member-security-and-sessions.webm' },
    { id: 'S5', name: '05-admin-governance-circuit-breaker', file: '05-admin-governance-circuit-breaker.webm' },
    { id: 'S6', name: '06-employee-openldap-lifecycle', file: '06-employee-openldap-lifecycle.webm' },
  ] as const

  test('playwright.record.config.ts --list 全部 6 支場景就緒且不送出請求', async () => {
    const result = await runRecordList(COMPLETE_RECORD_ENV)
    expect(result.code, `輸出：\n${result.output}`).toBe(0)
    expect(result.requests).toBe('')
    for (const s of ALL_SCENARIOS) {
      expect(result.output, `缺少場景 ${s.name}`).toContain(s.name)
    }
  })

  test('離線展示頁於 6 支影片皆存在時全數標示已錄製', () => {
    const outDir = mkdtempSync(join(tmpdir(), 'e2e-236-index-'))
    try {
      for (const s of ALL_SCENARIOS) {
        writeFileSync(join(outDir, s.file), 'dummy')
      }
      execFileSync('npm', ['run', '--silent', 'record:index', '--', outDir], { cwd: ROOT, encoding: 'utf8' })

      const html = readFileSync(join(outDir, 'index.html'), 'utf8')
      expect(html).not.toContain('尚未錄製')
      for (const s of ALL_SCENARIOS) {
        expect(html).toContain(`data-scenario="${s.id}"`)
        expect(html).toContain(`./${s.file}`)
      }
    } finally {
      rmSync(outDir, { recursive: true, force: true })
    }
  })

  test('README.md 補齊隔離錄影環境變數、Compose 疊加啟動／清理、錄影與展示頁檢視說明', () => {
    const readme = readFileSync(join(ROOT, 'README.md'), 'utf8')
    expect(readme, '須說明 E2E_DEMO_HUB_PORT 隔離埠與 8094 防護規則').toContain('E2E_DEMO_HUB_PORT')
    expect(readme, '須說明預設 demo 埠 8094 不可使用').toContain('8094')
    expect(readme, '須說明 docker-compose.record.yml 疊加啟動與清理指令').toContain('docker-compose.record.yml')
    expect(readme, '須說明 npm run record:scenarios 錄影指令').toContain('npm run record:scenarios')
    expect(readme, '須說明離線展示頁 artifacts/scenario-videos/index.html').toContain('artifacts/scenario-videos/index.html')
  })

  test('選配手動錄影工作流僅設定 workflow_dispatch、支援全部或單一場景並上傳 14 天 Artifact', () => {
    const workflowsDir = join(ROOT, '.github/workflows')
    const workflowFiles = readdirSync(workflowsDir).filter(
      (f) => /\.(ya?ml)$/i.test(f) && f !== 'ci.yml',
    )
    expect(workflowFiles.length, '.github/workflows/ 須新增選配手動錄影工作流檔案').toBeGreaterThan(0)

    const recordWorkflow = workflowFiles
      .map((name) => ({
        name,
        raw: readFileSync(join(workflowsDir, name), 'utf8'),
      }))
      .find((f) => f.raw.includes('record:scenarios') || f.raw.includes('scenario-videos'))

    expect(recordWorkflow, '須有執行 record:scenarios 或產出 scenario-videos 的工作流').toBeTruthy()
    const doc = parseYaml(recordWorkflow!.raw) as {
      on?: Record<string, { inputs?: Record<string, { type?: string; options?: string[]; default?: string }> }>
      permissions?: Record<string, string>
      jobs?: Record<string, { steps?: Array<{ uses?: string; with?: Record<string, unknown>; run?: string }> }>
    }

    const triggers = Object.keys(doc.on ?? {})
    expect(triggers, '不可掛載 push／pull_request，僅限 workflow_dispatch').toEqual(['workflow_dispatch'])

    const inputs = Object.values(doc.on?.workflow_dispatch?.inputs ?? {})
    expect(inputs.length, 'workflow_dispatch 須提供場景選擇輸入').toBeGreaterThan(0)
    const scenarioInput = inputs.find((i) => Array.isArray(i.options) && i.options.length >= 7)
    expect(scenarioInput, '須提供「全部」與 S1～S6 單一場景選項').toBeTruthy()

    const allJobs = Object.values(doc.jobs ?? {})
    const allSteps = allJobs.flatMap((job) => job.steps ?? [])
    const runText = allSteps.map((s) => s.run ?? '').join('\n')
    const jobsText = JSON.stringify(allJobs)
    expect(runText, '工作流須啟動隔離錄影 Compose 疊加層').toContain('docker-compose.record.yml')
    expect(jobsText, '工作流須設定 E2E_DEMO_HUB_PORT').toContain('E2E_DEMO_HUB_PORT')
    expect(runText, '工作流須執行 npm run record:scenarios').toContain('npm run record:scenarios')

    const uploadStep = allSteps.find((s) => (s.uses ?? '').startsWith('actions/upload-artifact'))
    expect(uploadStep, '須使用 actions/upload-artifact 上傳錄影產物').toBeTruthy()
    expect(String(uploadStep?.with?.path ?? '')).toContain('artifacts/scenario-videos')
    expect(uploadStep?.with?.['retention-days']).toBe(14)

    const ciRaw = readFileSync(join(workflowsDir, 'ci.yml'), 'utf8')
    expect(ciRaw, 'PR 必跑 ci.yml 不得納入錄影工作').not.toContain('record:scenarios')
    expect(ciRaw, 'PR 必跑 ci.yml 不得納入 docker-compose.record.yml').not.toContain('docker-compose.record.yml')
  })
})
