import { shallowRef } from 'vue'
import type { ProblemDetails } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''
const BASE = `${API_BASE}/api/v1/auth/external/complete`
const FALLBACK_ERROR: ProblemDetails = {
  type: 'about:blank',
  title: '無法連線或伺服器回應異常，請稍後再試。',
  status: 503,
}

function parseRetryAfterSeconds(value: string | null): number | undefined {
  const trimmed = value?.trim()
  if (!trimmed || !/^\d+$/.test(trimmed)) return undefined
  const seconds = Number(trimmed)
  return seconds > 0 ? seconds : undefined
}

// 拿不到可用 Email 的社群登入：補填 Email → 寄驗證碼 → 驗證完成註冊並登入。
export function useSocialSignup(ticket: string) {
  const isSubmitting = shallowRef(false)
  const error = shallowRef<ProblemDetails | null>(null)
  const codeSent = shallowRef(false)
  const lastSentEmail = shallowRef<string | null>(null)

  async function post(path: string, body: unknown) {
    isSubmitting.value = true
    error.value = null
    try {
      // Cookie 綁定發起登入的瀏覽器，須帶憑證。
      const response = await apiFetch(`${BASE}${path}`, {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      })
      const data = response.status === 202 ? null : await response.json().catch(() => null)
      if (!response.ok) {
        const problem = (data && typeof data === 'object' ? data : null) as ProblemDetails | null
        const base: ProblemDetails = problem?.title
          ? problem
          : { type: 'about:blank', title: FALLBACK_ERROR.title, status: response.status || 500 }
        const retryAfter = base.retryAfterSeconds ?? parseRetryAfterSeconds(response.headers.get('Retry-After'))
        error.value = retryAfter ? { ...base, retryAfterSeconds: retryAfter } : base
        return { ok: false, data }
      }
      if (response.status !== 202 && data === null) {
        error.value = FALLBACK_ERROR
        return { ok: false, data: null }
      }
      return { ok: true, data }
    } catch {
      error.value = FALLBACK_ERROR
      return { ok: false, data: null }
    } finally {
      isSubmitting.value = false
    }
  }

  async function sendCode(email: string) {
    const { ok } = await post('', { ticket, email })
    if (ok) {
      codeSent.value = true
      lastSentEmail.value = email
    }
    return ok
  }

  function resetEmail() {
    codeSent.value = false
    error.value = null
  }

  function restoreCodeEntry() {
    if (!lastSentEmail.value) {
      return null
    }
    codeSent.value = true
    error.value = null
    return lastSentEmail.value
  }

  // 轉址使用後端回傳、已校驗過的 returnUrl。
  async function verify(email: string, code: string) {
    const { ok, data } = await post('/verify', { ticket, email, code })
    if (ok) {
      window.location.assign((data as { returnUrl?: string }).returnUrl ?? '/member')
    }
    return ok
  }

  return { isSubmitting, error, codeSent, lastSentEmail, sendCode, resetEmail, restoreCodeEntry, verify }
}
