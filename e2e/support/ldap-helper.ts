import { execFileSync } from 'node:child_process'
import { randomUUID } from 'node:crypto'

const PEOPLE_DN = 'ou=people,dc=auth,dc=1111,dc=com.tw'
const GUID = /^[0-9a-f-]{36}$/i
const EMAIL = /^[\w.+-]+@[\w.-]+$/

function getProject(): string {
  const project = process.env.E2E_COMPOSE_PROJECT?.trim()
  if (!project) throw new Error('未設定 E2E_COMPOSE_PROJECT（e2e 使用的 docker compose 專案名稱）')
  return project
}

function psql(sql: string): string {
  return execFileSync(
    'docker',
    ['compose', '-p', getProject(), 'exec', '-T', 'postgres', 'psql', '-U', 'member_api', '-d', 'member_api', '-v', 'ON_ERROR_STOP=1', '-tAc', sql],
    { cwd: process.cwd(), stdio: 'pipe', encoding: 'utf8' },
  ).trim()
}

function ldapExec(cmd: string, args: string[], input?: string): string {
  return execFileSync(
    'docker',
    ['compose', '-p', getProject(), 'exec', '-T', 'openldap', cmd, '-Q', '-Y', 'EXTERNAL', '-H', 'ldapi:///', ...args],
    { cwd: process.cwd(), stdio: 'pipe', encoding: 'utf8', input },
  )
}

function formatLdapTime(daysAgo: number): string {
  const d = new Date(Date.now() - daysAgo * 86_400_000)
  return d.toISOString().replace(/[-:T]/g, '').slice(0, 14) + 'Z'
}

function parseLdapTime(raw: string): string {
  const m = /^(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})Z$/.exec(raw.trim())
  if (!m) throw new Error(`無法解析 LDAP 時間：${raw}`)
  return `${m[1]}-${m[2]}-${m[3]}T${m[4]}:${m[5]}:${m[6]}Z`
}

export interface SeedLdapEmployeeOptions {
  email: string
  password: string
  emailVerified?: boolean
  pwdReset?: boolean
  backdateDays?: number
}

/** 在隔離環境的 OpenLDAP 與 PostgreSQL 建立一名 Active 的 LDAP 員工帳號。 */
export function seedLdapEmployee(opts: SeedLdapEmployeeOptions): { memberId: string } {
  if (!EMAIL.test(opts.email)) throw new Error(`非法 email：${opts.email}`)

  const memberId = randomUUID()
  const dn = `uid=${memberId},${PEOPLE_DN}`
  const ldifLines = [
    `dn: ${dn}`,
    'objectClass: inetOrgPerson',
    `uid: ${memberId}`,
    `cn: ${opts.email}`,
    'sn: Employee',
    `mail: ${opts.email}`,
    `userPassword: ${opts.password}`,
  ]
  if (opts.pwdReset) {
    ldifLines.push('pwdReset: TRUE')
  }
  ldapExec('ldapadd', [], ldifLines.join('\n') + '\n')

  if (opts.backdateDays !== undefined) {
    const targetTime = formatLdapTime(opts.backdateDays)
    ldapExec(
      'ldapmodify',
      ['-e', 'relax'],
      `dn: ${dn}\nchangetype: modify\nreplace: pwdChangedTime\npwdChangedTime: ${targetTime}\n`,
    )
  }

  const searchOut = ldapExec('ldapsearch', ['-LLL', '-b', dn, '-s', 'base', 'entryUUID', 'pwdChangedTime'])
  const entryUuid = /entryUUID:\s*([0-9a-f-]{36})/i.exec(searchOut)?.[1]
  if (!entryUuid || !GUID.test(entryUuid)) throw new Error(`找不到 entryUUID：${searchOut}`)

  const changedMatch = /pwdChangedTime:\s*(\d{14}Z)/.exec(searchOut)?.[1]
  const changedAtSql = changedMatch ? `'${parseLdapTime(changedMatch)}'::timestamptz` : 'NULL'
  const verifiedSql = opts.emailVerified ? 'now()' : 'NULL'
  const displayName = opts.email.split('@')[0]
  const stamp = randomUUID().replaceAll('-', '')

  psql(
    `DELETE FROM members WHERE lower(email)=lower('${opts.email}'); ` +
    `INSERT INTO members (id, email, display_name, password_hash, auth_source, ldap_entry_uuid, password_changed_at, status, role, security_stamp, email_verified_at, created_at) ` +
    `VALUES ('${memberId}', '${opts.email}', '${displayName}', NULL, 'ldap', '${entryUuid}', ${changedAtSql}, 1, 'employee', '${stamp}', ${verifiedSql}, now());`,
  )

  return { memberId }
}

/** 回溯既有會員在資料庫鏡像與 OpenLDAP 的密碼變更時間。 */
export function backdateLdapEmployeePassword(email: string, memberId: string, daysAgo: number): void {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  if (!GUID.test(memberId)) throw new Error(`非法 memberId：${memberId}`)

  const dn = `uid=${memberId},${PEOPLE_DN}`
  const targetTime = formatLdapTime(daysAgo)
  ldapExec(
    'ldapmodify',
    ['-e', 'relax'],
    `dn: ${dn}\nchangetype: modify\nreplace: pwdChangedTime\npwdChangedTime: ${targetTime}\n`,
  )
  psql(`UPDATE members SET password_changed_at = now() - interval '${Math.floor(daysAgo)} days' WHERE id='${memberId}'`)
}

/** 查詢會員的 email_verified_at 是否已寫入。 */
export function isEmailVerifiedInDb(email: string): boolean {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  return psql(`SELECT email_verified_at IS NOT NULL FROM members WHERE lower(email)=lower('${email}')`) === 't'
}

/** 查詢 OpenLDAP 條目是否設有 pwdEndTime。 */
export function hasPwdEndTimeInLdap(memberId: string): boolean {
  if (!GUID.test(memberId)) throw new Error(`非法 memberId：${memberId}`)
  const dn = `uid=${memberId},${PEOPLE_DN}`
  const out = ldapExec('ldapsearch', ['-LLL', '-b', dn, '-s', 'base', 'pwdEndTime'])
  return /^pwdEndTime:/m.test(out)
}

/** 以員工 DN 與密碼直接向隔離環境 OpenLDAP 嘗試 simple bind，回傳是否成功。 */
export function canBindInLdap(memberId: string, password: string): boolean {
  if (!GUID.test(memberId)) throw new Error(`非法 memberId：${memberId}`)
  const dn = `uid=${memberId},${PEOPLE_DN}`
  try {
    execFileSync(
      'docker',
      [
        'compose', '-p', getProject(), 'exec', '-T', '-e', 'LDAPTLS_REQCERT=never',
        'openldap', 'ldapwhoami', '-x', '-H', 'ldaps://localhost:636', '-D', dn, '-w', password,
      ],
      { cwd: process.cwd(), stdio: 'pipe', encoding: 'utf8' },
    )
    return true
  } catch {
    return false
  }
}
