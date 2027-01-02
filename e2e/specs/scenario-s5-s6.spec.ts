import { execFileSync, spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { expect, test } from '@playwright/test'

// #235：S5（管理員治理／緊急斷路／停權稽核）與 S6（OpenLDAP 員工帳號全生命週期）錄影劇本契約測試。
// 不需啟動容器，透過 network-tripwire.cjs 確保 --list 檢查未送出任何網路或 docker 請求。

const ROOT = resolve(__dirname, '../..')
const TRIPWIRE = join(ROOT, 'e2e/support/network-tripwire.cjs')
const RECORD_CONFIG = 'playwright.record.config.ts'

const COMPLETE_RECORD_ENV: Record<string, string> = {
  E2E_COMPOSE_PROJECT: 'auth-e2e-235-guard',
  E2E_MEMBER_PORT: '23500',
  E2E_AUTH_PORT: '23501',
  E2E_DEVELOPER_PORT: '23502',
  E2E_ADMIN_PORT: '23503',
  E2E_MAILPIT_PORT: '23504',
  E2E_SMSPIT_PORT: '23505',
  E2E_DEMO_HUB_PORT: '23506',
}

function runRecordList() {
  const dir = mkdtempSync(join(tmpdir(), 'e2e-235-'))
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
        ...COMPLETE_RECORD_ENV,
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

test.describe('S5 與 S6 錄影劇本契約（#235）', () => {
  test('playwright.record.config.ts --list 包含 S5 與 S6 劇本且不送出請求', async () => {
    const result = await runRecordList()
    expect(result.code, `輸出：\n${result.output}`).toBe(0)
    expect(result.requests).toBe('')
    expect(result.output).toContain('05-admin-governance-circuit-breaker')
    expect(result.output).toContain('06-employee-openldap-lifecycle')
  })

  test('S5 與 S6 劇本檔案存在且使用 Director 並輸出對應 .webm 檔名', () => {
    const scenarios = [
      {
        id: 'S5',
        script: 'e2e/scenarios/05-admin-governance-circuit-breaker.scenario.ts',
        video: '05-admin-governance-circuit-breaker.webm',
      },
      {
        id: 'S6',
        script: 'e2e/scenarios/06-employee-openldap-lifecycle.scenario.ts',
        video: '06-employee-openldap-lifecycle.webm',
      },
    ] as const

    for (const s of scenarios) {
      const fullPath = join(ROOT, s.script)
      expect(existsSync(fullPath), `缺少劇本檔案 ${s.script}`).toBe(true)
      const content = readFileSync(fullPath, 'utf8')
      expect(content, `${s.script} 須使用 Director`).toContain(`'${s.id}'`)
      expect(content, `${s.script} 須呼叫 saveScenarioVideo 輸出 ${s.video}`).toContain(s.video)
    }
  })

  test('離線展示頁於存在 S5、S6 影片時正確標示已錄製', () => {
    const outDir = mkdtempSync(join(tmpdir(), 'e2e-235-index-'))
    try {
      writeFileSync(join(outDir, '05-admin-governance-circuit-breaker.webm'), 'dummy')
      writeFileSync(join(outDir, '06-employee-openldap-lifecycle.webm'), 'dummy')
      execFileSync('npm', ['run', '--silent', 'record:index', '--', outDir], { cwd: ROOT, encoding: 'utf8' })

      const html = readFileSync(join(outDir, 'index.html'), 'utf8')
      const s5Start = html.indexOf('data-scenario="S5"')
      const s6Start = html.indexOf('data-scenario="S6"')
      expect(s5Start).toBeGreaterThan(-1)
      expect(s6Start).toBeGreaterThan(s5Start)

      expect(html.slice(s5Start, s6Start)).toContain('已錄製')
      expect(html.slice(s5Start, s6Start)).not.toContain('尚未錄製')
      expect(html.slice(s6Start)).toContain('已錄製')
      expect(html.slice(s6Start)).not.toContain('尚未錄製')
    } finally {
      rmSync(outDir, { recursive: true, force: true })
    }
  })
})
