import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { get } from 'node:http'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { expect, test } from '@playwright/test'

// #205：隔離設定不完整時，Playwright 必須在送出任何請求、執行任何測試前中止。
// 單獨執行（不需要啟動任何容器）：設定好 E2E_* 後 `npx playwright test isolation-guard.spec`。
// 完整測試中由 `npm run test:e2e` 一併執行。
// 子行程一律只跑 isolation-guard-canary，並注入 network-tripwire，不會連到任何環境。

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
function start(command: string, args: string[], isolation: Env, extra: Env = {}) {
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
      ...extra,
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
const NPM: Entry = { name: 'npm run test:e2e', command: 'npm', args: ['run', 'test:e2e', '--', CANARY, '--reporter=list'] }
const LIST: Entry = { name: 'npx playwright test --list', command: 'npx', args: [...NPX.args, '--list'] }

async function run(entry: Entry, isolation: Env) {
  const child = start(entry.command, entry.args, isolation)
  const timer = setTimeout(child.kill, 60_000)
  try {
    const code = await child.exit
    return { code, output: child.output(), canaryRan: child.canaryRan(), requests: child.requests() }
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

test('攔截器確實會記錄並阻擋連線與 docker（讓「沒有送出請求」的斷言有意義）', async () => {
  const script = `
    const attempt = (fn) => { try { fn() } catch {} }
    attempt(() => require('node:child_process').execFileSync('docker', ['version']))
    attempt(() => require('node:http').get('http://127.0.0.1:20598'))
    fetch('http://127.0.0.1:20599').catch(() => {})
  `
  const child = start(process.execPath, ['-e', script, '--'], {})
  try {
    await child.exit
    expect(child.requests().split('\n')).toEqual(['execFileSync docker', 'connect 127.0.0.1:20598', 'connect 127.0.0.1:20599'])
  } finally {
    await child.dispose()
  }
})

test.describe('完全沒設定', () => {
  for (const entry of [NPX, NPM, LIST]) {
    test(`${entry.name} 中止並指出全部七個變數`, async () => {
      await expectAborted(entry, {}, ALL_VARS)
    })
  }
})

test.describe('只缺一個變數', () => {
  for (const name of ALL_VARS) {
    test(`缺 ${name}`, async () => {
      await expectAborted(NPX, without(name), [name], otherPorts(name))
    })
  }
})

test.describe('埠號等於主環境預設值', () => {
  const cases = [
    ...PORT_VARS.map((name, i) => [name, MAIN_PORTS[i]]), // 自己的預設值
    ...PORT_VARS.map((name, i) => [name, MAIN_PORTS[(i + 1) % MAIN_PORTS.length]]), // 別的服務的預設值
    ['E2E_MEMBER_PORT', '08080'], // 數值相同的另一種寫法
  ]
  for (const [name, port] of cases) {
    test(`${name}=${port}`, async () => {
      await expectAborted(NPX, { ...COMPLETE, [name]: port }, [name], otherPorts(name))
    })
  }
})

test.describe('空白或非數字', () => {
  const cases = [
    ['E2E_COMPOSE_PROJECT', ''],
    ['E2E_COMPOSE_PROJECT', '   '],
    ['E2E_MEMBER_PORT', ''],
    ['E2E_AUTH_PORT', '   '],
    ['E2E_DEVELOPER_PORT', 'abc'],
    ['E2E_ADMIN_PORT', '20503a'],
    ['E2E_MAILPIT_PORT', '205.4'],
    ['E2E_SMSPIT_PORT', '-1'],
  ]
  for (const [name, value] of cases) {
    test(`${name}=「${value}」`, async () => {
      await expectAborted(NPX, { ...COMPLETE, [name]: value }, [name], otherPorts(name))
    })
  }
})

test(`E2E_COMPOSE_PROJECT 等於主環境專案名稱 ${MAIN_PROJECT}`, async () => {
  await expectAborted(NPX, { ...COMPLETE, E2E_COMPOSE_PROJECT: MAIN_PROJECT }, ['E2E_COMPOSE_PROJECT'], PORT_VARS)
})

test.describe('埠號互相重複', () => {
  const pairs = [
    ['E2E_MEMBER_PORT', 'E2E_AUTH_PORT'],
    ['E2E_DEVELOPER_PORT', 'E2E_ADMIN_PORT'],
    ['E2E_MAILPIT_PORT', 'E2E_SMSPIT_PORT'],
    ['E2E_MEMBER_PORT', 'E2E_SMSPIT_PORT'],
  ]
  for (const [first, second] of pairs) {
    test(`${first} 與 ${second} 相同`, async () => {
      await expectAborted(NPX, { ...COMPLETE, [second]: COMPLETE[first] }, [first, second], otherPorts(first, second))
    })
  }
})

test.describe('設定完整時照常執行', () => {
  for (const entry of [NPX, NPM]) {
    test(entry.name, async () => {
      const result = await run(entry, COMPLETE)
      expect(result.code, result.output).toBe(0)
      expect(result.canaryRan).toBe(true)
      expect(result.requests).toBe('')
    })
  }

  test(LIST.name, async () => {
    const result = await run(LIST, COMPLETE)
    expect(result.code, result.output).toBe(0)
    expect(result.output).toContain(CANARY)
    expect(result.canaryRan).toBe(false)
  })
})

// UI 模式：PWTEST_UNDER_TEST=1 讓 Playwright 只開本機伺服器、不開瀏覽器；不連上它就不會執行任何測試。
const UI_ENV = { PWTEST_UNDER_TEST: '1' }
const UI_ARGS = ['--ui-port=0', '--ui-host=127.0.0.1']
const listeningUrl = (output: string) => /Listening on (http:\S+)/.exec(output)?.[1]

async function startUi(command: string, args: string[], isolation: Env) {
  const child = start(command, [...args, ...UI_ARGS], isolation, UI_ENV)
  let exited = false
  void child.exit.then(() => { exited = true })
  await expect.poll(() => exited || Boolean(listeningUrl(child.output())), { timeout: 30_000 }).toBe(true)
  return child
}

/** 模擬在 UI 按下「執行」：經 UI 伺服器的 websocket 只執行探針 */
async function runFromUi(url: string) {
  const location = await new Promise<string>((done, fail) => {
    get(url, (res) => { res.resume(); done(res.headers.location!) }).on('error', fail)
  })
  const guid = new URL(location, url).searchParams.get('ws')
  const socket = new WebSocket(new URL(`/${guid}`, url.replace(/^http/, 'ws')))
  const errors: string[] = []
  const pending = new Map<number, (message: { result?: { status: string }; error?: unknown }) => void>()
  let lastId = 0
  const send = (method: string, params: object) =>
    new Promise<{ result?: { status: string }; error?: unknown }>((done) => {
      pending.set(++lastId, done)
      socket.send(JSON.stringify({ id: lastId, method, params }))
    })
  socket.onmessage = (event) => {
    const message = JSON.parse(String(event.data))
    if (message.id) pending.get(message.id)?.(message)
    else if (message.params?.method === 'onError') errors.push(message.params.params.error.message ?? '')
  }
  const closed = new Promise<{ error: string }>((done) => { socket.onclose = () => done({ error: '伺服器中斷連線' }) })
  await new Promise((done, fail) => { socket.onopen = done; socket.onerror = fail })
  await Promise.race([send('initialize', {}), closed])
  const reply = await Promise.race([send('runTests', { locations: [CANARY] }), closed])
  socket.close()
  return { status: 'result' in reply ? reply.result?.status : undefined, errors: errors.join('\n') }
}

test.describe('UI 模式', () => {
  test('npm run test:e2e:ui 沒有設定時，啟動就中止', async () => {
    const child = await startUi('npm', ['run', 'test:e2e:ui', '--'], {})
    try {
      expect(listeningUrl(child.output()), '不應啟動 UI 伺服器').toBeUndefined()
      expect(await child.exit).not.toBe(0)
      expect(child.canaryRan()).toBe(false)
      expect(child.requests()).toBe('')
      expectNames(child.output(), ALL_VARS, [])
    } finally {
      await child.dispose()
    }
  })

  // 直接執行時 CLI 啟動當下不載入 config，無法要求立即結束；要求的是按下執行時中止。
  test('npx playwright test --ui 沒有設定時，不執行任何測試', async () => {
    const child = await startUi('npx', ['--no-install', 'playwright', 'test', '--ui'], {})
    try {
      const url = listeningUrl(child.output())
      if (url) {
        const reply = await runFromUi(url)
        expect.soft(reply.status, '執行結果不應是通過').not.toBe('passed')
        expectNames(`${child.output()}\n${reply.errors}`, ALL_VARS, [])
      } else {
        expect.soft(await child.exit).not.toBe(0)
        expectNames(child.output(), ALL_VARS, [])
      }
      expect.soft(child.canaryRan(), '不應執行任何測試').toBe(false)
      expect.soft(child.requests(), '不應送出任何請求').toBe('')
    } finally {
      await child.dispose()
    }
  })

  test('npx playwright test --ui 設定完整時照常執行', async () => {
    const child = await startUi('npx', ['--no-install', 'playwright', 'test', '--ui'], COMPLETE)
    try {
      const reply = await runFromUi(listeningUrl(child.output())!)
      expect(reply.status, reply.errors).toBe('passed')
      expect(child.canaryRan()).toBe(true)
      expect(child.requests()).toBe('')
    } finally {
      await child.dispose()
    }
  })
})
