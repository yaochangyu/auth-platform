import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { expect, test } from '@playwright/test'
import { assertIsolation } from '../support/isolation-guard'

// #205：隔離設定不完整時，Playwright 必須在送出任何請求、執行任何測試前中止。
// 單獨執行（不需要啟動任何容器）：設定好 E2E_* 後 `npx playwright test isolation-guard.spec`。
// 完整測試中由 `npm run test:e2e` 一併執行。
// 判斷規則直接測 assertIsolation；接線用子行程驗證。子行程只跑不做任何連線的 isolation-guard-canary，
// 所以紅燈時也碰不到任何環境；network-tripwire 另外證明 config 與防護本身沒有送出請求。

const ROOT = resolve(__dirname, '../..')
const TRIPWIRE = join(ROOT, 'e2e/support/network-tripwire.cjs')
const CANARY = 'isolation-guard-canary'

const PORT_VARS = ['E2E_MEMBER_PORT', 'E2E_AUTH_PORT', 'E2E_DEVELOPER_PORT', 'E2E_ADMIN_PORT', 'E2E_MAILPIT_PORT', 'E2E_SMSPIT_PORT']
const ALL_VARS = ['E2E_COMPOSE_PROJECT', ...PORT_VARS]
const MAIN_PORTS = ['8080', '8091', '8092', '8093', '8025', '8026']
const MAIN_PROJECT = 'auth-platform'

type Env = Record<string, string>

const COMPLETE: Env = {
  E2E_COMPOSE_PROJECT: 'auth-e2e-guard',
  E2E_MEMBER_PORT: '20500',
  E2E_AUTH_PORT: '20501',
  E2E_DEVELOPER_PORT: '20502',
  E2E_ADMIN_PORT: '20503',
  E2E_MAILPIT_PORT: '20504',
  E2E_SMSPIT_PORT: '20505',
}

const without = (name: string): Env => Object.fromEntries(Object.entries(COMPLETE).filter(([key]) => key !== name))

/** 建立子行程：清掉外層的 E2E_* 與 Playwright 內部變數，只帶入本案例指定的隔離設定 */
function start(command: string, args: string[], isolation: Env) {
  const dir = mkdtempSync(join(tmpdir(), 'e2e-205-'))
  const marker = join(dir, 'canary')
  const netlog = join(dir, 'netlog')
  const inherited = Object.fromEntries(
    Object.entries(process.env).filter(([key]) => !/^(E2E_|TEST_|PW_|PWTEST_|FORCE_COLOR$|NODE_OPTIONS$)/.test(key)),
  )
  const proc = spawn(command, [...args, `--output=${join(dir, 'results')}`], {
    cwd: ROOT,
    env: {
      ...inherited,
      ...isolation,
      npm_config_update_notifier: 'false', // npm 定期檢查新版會被記成送出請求
      NODE_OPTIONS: `--require=${TRIPWIRE}`,
      E2E_GUARD_CANARY: marker,
      E2E_GUARD_NETLOG: netlog,
    },
    detached: true, // 整個行程群組一起結束（npm → playwright → worker）
  })
  let output = ''
  proc.stdout.on('data', (chunk) => { output += chunk })
  proc.stderr.on('data', (chunk) => { output += chunk })
  const exit = new Promise<number | null>((done) => proc.on('close', done))
  const kill = () => {
    if (proc.exitCode === null && proc.signalCode === null) process.kill(-proc.pid!, 'SIGKILL')
  }
  return {
    exit,
    kill,
    output: () => output,
    canaryRan: () => existsSync(marker),
    browserArgs: () => (existsSync(marker) ? readFileSync(marker, 'utf8') : ''),
    requests: () => (existsSync(netlog) ? readFileSync(netlog, 'utf8').trim() : ''),
    async dispose() {
      kill()
      await exit
      rmSync(dir, { recursive: true, force: true })
    },
  }
}

type Entry = { name: string; command: string; args: string[] }
const NPX: Entry = { name: 'npx playwright test', command: 'npx', args: ['--no-install', 'playwright', 'test', CANARY, '--reporter=list'] }
const NPM: Entry = { name: 'npm run test:e2e', command: 'npm', args: ['run', '--silent', 'test:e2e', '--', CANARY, '--reporter=list'] }
const LIST: Entry = { name: 'npx playwright test --list', command: 'npx', args: [...NPX.args, '--list'] }

async function run(entry: Entry, isolation: Env) {
  const child = start(entry.command, entry.args, isolation)
  const timer = setTimeout(child.kill, 60_000)
  try {
    const code = await child.exit
    return { code, output: child.output(), canaryRan: child.canaryRan(), browserArgs: child.browserArgs(), requests: child.requests() }
  } finally {
    clearTimeout(timer)
    await child.dispose()
  }
}

/** 只看錯誤訊息本身：Playwright 附上的原始碼框與堆疊可能含有其他變數名稱 */
const messageOf = (output: string) =>
  output.split('\n').filter((line) => !/^\s*(>?\s*\d+\s*\||\||at )/.test(line)).join('\n')

function expectNames(output: string, named: string[], notNamed: string[]) {
  const message = messageOf(output)
  for (const name of named) expect.soft(message, `訊息應指出 ${name}`).toContain(name)
  for (const name of notNamed) expect.soft(message, `訊息不應指向 ${name}`).not.toContain(name)
}

async function expectAborted(entry: Entry, isolation: Env, named: string[], notNamed: string[] = []) {
  const result = await run(entry, isolation)
  expect.soft(result.code, `結束碼應非 0；輸出：\n${result.output}`).not.toBe(0)
  expect.soft(result.code, '應自行結束，而非逾時被砍').not.toBeNull()
  expect.soft(result.canaryRan, '不應執行任何測試').toBe(false)
  expect.soft(result.requests, '不應送出任何請求').toBe('')
  expectNames(result.output, named, notNamed)
}

const otherPorts = (...names: string[]) => PORT_VARS.filter((name) => !names.includes(name))

/** assertIsolation 的錯誤訊息；沒有丟錯時為空字串 */
function rejection(env: Record<string, string | undefined>) {
  try {
    assertIsolation(env)
    return ''
  } catch (error) {
    return String(error)
  }
}

function expectRejected(label: string, env: Record<string, string | undefined>, named: string[], notNamed: string[] = []) {
  const message = rejection(env)
  for (const name of named) expect.soft(message, `${label}：訊息應指出 ${name}`).toContain(name)
  for (const name of notNamed) expect.soft(message, `${label}：訊息不應指向 ${name}`).not.toContain(name)
}

test.describe('隔離設定判斷', () => {
  test('完全沒設定時指出全部七個變數', () => {
    expectRejected('空環境', {}, ALL_VARS)
  })

  test('缺一個變數或只有空白時只指出該變數', () => {
    for (const name of ALL_VARS) {
      for (const value of [undefined, '', '   ']) {
        expectRejected(`${name}=「${value}」`, { ...COMPLETE, [name]: value }, [name], otherPorts(name))
      }
    }
  })

  test('埠號等於任一主環境預設值時拒絕', () => {
    for (const name of PORT_VARS) {
      for (const port of [...MAIN_PORTS, '08080']) {
        expectRejected(`${name}=${port}`, { ...COMPLETE, [name]: port }, [name], otherPorts(name))
      }
    }
  })

  // 瀏覽器會忽略無效的對應規則，改連原埠，也就是主環境
  test('無效埠號時拒絕', () => {
    for (const name of PORT_VARS) {
      for (const value of ['abc', '20503a', '205.4', '-1', '0', '65536', '70000']) {
        expectRejected(`${name}=${value}`, { ...COMPLETE, [name]: value }, [name], otherPorts(name))
      }
    }
  })

  // db-helper、ldap-helper 會先 trim 專案名稱再使用
  test(`E2E_COMPOSE_PROJECT 等於主環境專案名稱 ${MAIN_PROJECT} 時拒絕`, () => {
    for (const value of [MAIN_PROJECT, ` ${MAIN_PROJECT} `]) {
      expectRejected(`「${value}」`, { ...COMPLETE, E2E_COMPOSE_PROJECT: value }, ['E2E_COMPOSE_PROJECT'], PORT_VARS)
    }
  })

  test('埠號互相重複時指出兩個變數', () => {
    for (const [i, first] of PORT_VARS.entries()) {
      for (const second of PORT_VARS.slice(i + 1)) {
        expectRejected(`${first}＝${second}`, { ...COMPLETE, [second]: COMPLETE[first] }, [first, second], otherPorts(first, second))
      }
    }
  })

  test('設定完整時通過', () => {
    expect(rejection(COMPLETE)).toBe('')
    for (const port of ['1', '65535', ' 20500 ']) expect.soft(rejection({ ...COMPLETE, E2E_MEMBER_PORT: port }), `「${port}」`).toBe('')
    expect.soft(rejection({ ...COMPLETE, E2E_COMPOSE_PROJECT: 'auth-platform-e2e' })).toBe('')
  })
})

test('攔截器確實會記錄並阻擋連線與 docker（讓「沒有送出請求」的斷言有意義）', async () => {
  const script = `
    const attempt = (fn) => { try { fn() } catch {} }
    attempt(() => require('node:child_process').execFileSync('docker', ['version']))
    attempt(() => require('node:child_process').execFileSync('sh', ['-c', 'docker version']))
    attempt(() => require('node:child_process').execFileSync('docker.exe', ['version']))
    attempt(() => require('node:http').get('http://127.0.0.1:20598'))
    fetch('http://127.0.0.1:20599').catch(() => {})
  `
  const child = start(process.execPath, ['-e', script, '--'], {})
  try {
    await child.exit
    expect(child.requests().split('\n')).toEqual([
      'execFileSync docker', 'execFileSync docker', 'execFileSync docker',
      'connect 127.0.0.1:20598', 'connect 127.0.0.1:20599',
    ])
  } finally {
    await child.dispose()
  }
})

test.describe('完全沒設定時啟動就中止', () => {
  for (const entry of [NPX, NPM, LIST]) {
    test(entry.name, async () => {
      await expectAborted(entry, {}, ALL_VARS)
    })
  }

  // --only-changed 讓 Playwright 在開 UI 前就結束，紅燈時也不會開伺服器或瀏覽器
  test('npm run test:e2e:ui', async () => {
    const entry = { name: 'npm run test:e2e:ui', command: 'npm', args: ['run', '--silent', 'test:e2e:ui', '--', '--only-changed'] }
    await expectAborted(entry, {}, ALL_VARS)
  })
})

test('只設一部分時中止並指出缺少的變數', async () => {
  await expectAborted(NPX, without('E2E_SMSPIT_PORT'), ['E2E_SMSPIT_PORT'], otherPorts('E2E_SMSPIT_PORT'))
})

test('埠號等於主環境預設值時中止', async () => {
  await expectAborted(NPX, { ...COMPLETE, E2E_MEMBER_PORT: '8080' }, ['E2E_MEMBER_PORT'], otherPorts('E2E_MEMBER_PORT'))
})

test('設定完整時 npm run test:e2e 照常執行', async () => {
  const result = await run(NPM, { ...COMPLETE, E2E_MEMBER_PORT: ' 20500 ' })
  expect(result.code, result.output).toBe(0)
  expect(result.canaryRan).toBe(true)
  for (const rule of ['member.1111.com.tw:8080 127.0.0.1:20500', 'auth.1111.com.tw:8091 127.0.0.1:20501', 'developer.1111.com.tw:8092 127.0.0.1:20502', 'admin.1111.com.tw:8093 127.0.0.1:20503']) {
    expect.soft(result.browserArgs, '瀏覽器連線須對應到隔離埠').toContain(`MAP ${rule},`)
  }
  expect(result.requests).toBe('')
})
