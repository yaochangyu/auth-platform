// e2e 隔離設定防護（#205）：缺少或指向主環境時，在送出任何請求前中止。訊息比照 scripts/lib-smoke-env.sh。
const PORT_VARS = ['E2E_MEMBER_PORT', 'E2E_AUTH_PORT', 'E2E_DEVELOPER_PORT', 'E2E_ADMIN_PORT', 'E2E_MAILPIT_PORT', 'E2E_SMSPIT_PORT'] as const
const MAIN_PORTS = [8080, 8091, 8092, 8093, 8025, 8026]
const MAIN_PROJECT = 'auth-platform'

export function assertIsolation(env: Record<string, string | undefined>): void {
  const problems: string[] = []

  // db-helper、ldap-helper 會先 trim 再使用，比對前同樣要 trim
  const project = env.E2E_COMPOSE_PROJECT?.trim()
  if (!project) problems.push('缺少 E2E_COMPOSE_PROJECT')
  else if (project === MAIN_PROJECT) problems.push(`E2E_COMPOSE_PROJECT=${project} 是主環境的 compose 專案`)

  const used = new Map<number, string>()
  for (const name of PORT_VARS) {
    const value = env[name]?.trim()
    const port = Number(value)
    if (!value) problems.push(`缺少 ${name}`)
    // 無效埠號會被瀏覽器忽略對應規則，改連原埠（主環境）
    else if (!/^\d+$/.test(value) || port < 1 || port > 65535) problems.push(`${name}=${value} 不是 1～65535 的埠號`)
    else if (MAIN_PORTS.includes(port)) problems.push(`${name}=${value} 是主環境的預設埠`)
    else if (used.has(port)) problems.push(`${used.get(port)} 與 ${name} 埠號相同`)
    else used.set(port, name)
  }

  if (problems.length) {
    throw new Error(
      [...problems.map((problem) => `  ✘ ${problem}`), 'e2e 只能在隔離環境執行，請依 README.md 設定後再執行。'].join('\n'),
    )
  }
}

/** 取得隔離環境的主機埠；不提供預設值，避免連到主環境（http.request 收到空值會改連 80 埠） */
export function e2ePort(name: (typeof PORT_VARS)[number]): string {
  const value = process.env[name]?.trim()
  if (!value) throw new Error(`缺少 ${name}`)
  return value
}

const MAIN_DEMO_HUB_PORT = 8094

/** 錄影設定專用隔離防護：除既有 assertIsolation 外，額外檢查 E2E_DEMO_HUB_PORT */
export function assertRecordIsolation(env: Record<string, string | undefined>): void {
  const problems: string[] = []
  try {
    assertIsolation(env)
  } catch (err) {
    const lines = String(err instanceof Error ? err.message : err)
      .split('\n')
      .filter((line) => line.startsWith('  ✘ '))
    problems.push(...lines.map((line) => line.replace(/^  ✘ /, '')))
  }

  const raw = env.E2E_DEMO_HUB_PORT?.trim()
  const port = Number(raw)
  if (!raw) {
    problems.push('缺少 E2E_DEMO_HUB_PORT')
  } else if (!/^\d+$/.test(raw) || port < 1 || port > 65535) {
    problems.push(`E2E_DEMO_HUB_PORT=${raw} 不是 1～65535 的埠號`)
  } else if (port === MAIN_DEMO_HUB_PORT || MAIN_PORTS.includes(port)) {
    problems.push(`E2E_DEMO_HUB_PORT=${raw} 是主環境的預設埠`)
  } else {
    for (const name of PORT_VARS) {
      if (Number(env[name]?.trim()) === port) {
        problems.push(`${name} 與 E2E_DEMO_HUB_PORT 埠號相同`)
      }
    }
  }

  if (problems.length) {
    throw new Error(
      [...problems.map((problem) => `  ✘ ${problem}`), '錄影只能在隔離環境執行，請依 README.md 設定後再執行。'].join('\n'),
    )
  }
}
