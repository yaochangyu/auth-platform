import { execFileSync } from 'node:child_process'

// 平台所有服務共用同一個 Postgres（member_api 資料庫／帳號）；以 execFile 傳參數，不經 shell。
// 必須由 E2E_COMPOSE_PROJECT 明確指定 compose 專案，避免改到使用者正在使用的資料庫。
const psql = (sql: string) => {
  const project = process.env.E2E_COMPOSE_PROJECT?.trim()
  if (!project) throw new Error('未設定 E2E_COMPOSE_PROJECT（e2e 使用的 docker compose 專案名稱）')
  return execFileSync('docker', ['compose', '-p', project, 'exec', '-T', 'postgres', 'psql', '-U', 'member_api', '-d', 'member_api', '-v', 'ON_ERROR_STOP=1', '-t', '-A', '-c', sql], {
    cwd: process.cwd(), // 由專案根目錄執行 playwright
    stdio: 'pipe',
    encoding: 'utf8',
  }).trim()
}

const GUID = /^[0-9a-f-]{36}$/i
const EMAIL = /^[\w.+-]+@[\w.-]+$/

/** 將會員升級為平台管理員（需在登入／換票之前，role 於換票時寫入 Token） */
export function promoteToAdmin(email: string, role: 'admin' | 'super_admin' = 'admin') {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`UPDATE members SET role='${role}' WHERE email='${email}'`)
}

/** 0: Pending, 1: Active, 2: Suspended */
export function setMemberStatus(email: string, status: 0 | 1 | 2) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`UPDATE members SET status=${status} WHERE email='${email}'`)
}

/** 0: Active, 1: PendingReview, 2: Suspended */
export function setApplicationStatus(appId: string, status: 0 | 1 | 2) {
  if (!GUID.test(appId)) throw new Error(`非法 appId：${appId}`)
  psql(`UPDATE developer_applications SET status=${status} WHERE id='${appId}'`)
}

/** 清除會員密碼雜湊，模擬尚未設定密碼的社群註冊會員 */
export function clearPasswordHash(email: string) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`UPDATE members SET password_hash=NULL WHERE email='${email}'`)
}

/** 清除會員 Email 驗證時間，模擬尚未驗證的存量帳號 */
export function clearEmailVerified(email: string) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`UPDATE members SET email_verified_at=NULL WHERE email='${email}'`)
}

const PHONE = /^09\d{8}$/

/** 直接設定會員已驗證手機號碼（避免測試間共用簡訊冷卻或額度） */
export function setVerifiedPhone(email: string, phone: string) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  if (!PHONE.test(phone)) throw new Error(`非法手機號碼：${phone}`)
  psql(`UPDATE members SET phone_number='${phone}', phone_verified_at=now() WHERE email='${email}'`)
}

/** 查詢會員資料庫的手機號碼欄位 */
export function getMemberPhone(email: string): string {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  return psql(`SELECT COALESCE(phone_number, '') FROM members WHERE email='${email}'`)
}

/** 回溯 Email OTP 寄送時間，跳過 60 秒重寄冷卻 */
export function clearEmailOtpCooldown(email: string) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`UPDATE email_otps SET sent_at = now() - interval '2 minutes' WHERE member_id = (SELECT id FROM members WHERE email='${email}')`)
}

/** 回溯資料庫會員的 password_changed_at，模擬密碼到期 */
export function backdatePasswordChangedAt(email: string, daysAgo: number) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`UPDATE members SET password_changed_at = now() - interval '${Math.floor(daysAgo)} days' WHERE lower(email)=lower('${email}')`)
}

/** 直接寫入一筆存量 Pending 會員（不經由註冊寄信） */
export function seedPendingMember(email: string) {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  psql(`INSERT INTO members (id, email, display_name, status, security_stamp, role, auth_source, created_at) VALUES (gen_random_uuid(), '${email}', '存量待驗證', 0, replace(gen_random_uuid()::text, '-', ''), 'member', 'database', now())`)
}

/** 直接寫入一筆寄送失敗的 outbox 信件（#172）；兩種狀態都不會被 worker 撿走 */
export function seedFailedEmail(email: string, subject: string, state: 'retrying' | 'exhausted') {
  if (!EMAIL.test(email)) throw new Error(`非法 email：${email}`)
  if (subject.includes("'")) throw new Error(`非法主旨：${subject}`)
  const [attempts, max, lastAttempt] = state === 'retrying' ? [2, 20, "now() + interval '1 day'"] : [5, 5, 'now()']
  psql(`INSERT INTO outbox_messages (id, to_email, subject, body, created_at, retry_count, attempt_count, max_retries, error_message, last_attempt_at) VALUES (gen_random_uuid(), '${email}', '${subject}', 'e2e-body-secret', now(), ${attempts}, ${attempts}, ${max}, 'e2e-smtp-secret', ${lastAttempt})`)
}

/** 直接寫入一筆系統操作的 ldap.drift 稽核紀錄（target_id 為不存在的會員 UUID） */
export function seedMissingMemberDriftAuditLog(targetMemberId: string) {
  if (!GUID.test(targetMemberId)) throw new Error(`非法 targetMemberId：${targetMemberId}`)
  psql(`INSERT INTO audit_logs (occurred_at, actor_member_id, client_ip, action, target_type, target_id, details_json) VALUES (now(), '00000000-0000-0000-0000-000000000000', 'system', 'ldap.drift', 'member', '${targetMemberId}', '{"reason":"entry_missing","authSource":"ldap"}'::jsonb)`)
}

const CONSENT_FIELD = /^(nickname|email|birthday|education|job_title|address|phone_number)$/

/** 寫入應用程式已核准（approved）的會員資料欄位申請設定 */
export function seedApprovedFieldConsents(
  appId: string,
  fields: Array<{ field: string; required: boolean; purpose: string }>,
) {
  if (!GUID.test(appId)) throw new Error(`非法 appId：${appId}`)
  psql(`DELETE FROM developer_application_field_consents WHERE application_id='${appId}' AND stage='approved'`)
  for (const item of fields) {
    if (!CONSENT_FIELD.test(item.field)) throw new Error(`非法欄位代碼：${item.field}`)
    if (item.purpose.includes("'")) throw new Error(`非法使用目的：${item.purpose}`)
    psql(
      `INSERT INTO developer_application_field_consents (id, application_id, stage, field, required, purpose) ` +
        `VALUES (gen_random_uuid(), '${appId}', 'approved', '${item.field}', ${item.required ? 'true' : 'false'}, '${item.purpose}')`,
    )
  }
}
