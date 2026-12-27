import { ref } from 'vue'
import type { ProblemDetails, TotpSetup, TwoFactorStatus } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'
import { isConnectionError } from '@/lib/connectionError'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''
const BASE = `${API_BASE}/api/v1/member/two-factor`

export function useTwoFactor() {
  const isLoading = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const status = ref<TwoFactorStatus | null>(null)
  const setup = ref<TotpSetup | null>(null)
  // 復原碼只在啟用或重新產生時回傳一次，關閉畫面後就看不到了。
  const recoveryCodes = ref<string[]>([])

  async function post(path: string, body: unknown) {
    isLoading.value = true
    error.value = null

    try {
      const response = await apiFetch(`${BASE}${path}`, {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      })
      const data = response.status === 204 ? null : await response.json()

      if (!response.ok) {
        error.value = data as ProblemDetails
      }

      return { ok: response.ok, data }
    } finally {
      isLoading.value = false
    }
  }

  async function fetchStatus() {
    error.value = null
    const response = await apiFetch(BASE, { credentials: 'include' })

    if (response.ok) {
      status.value = (await response.json()) as TwoFactorStatus
    } else if (isConnectionError(response)) {
      error.value = (await response.json()) as ProblemDetails
    }
  }

  async function startSetup(currentPassword: string) {
    const { ok, data } = await post('/totp/setup', { currentPassword })

    if (ok) {
      setup.value = data as TotpSetup
    }
  }

  async function enable(code: string) {
    const { ok, data } = await post('/totp/enable', { code })

    if (ok) {
      recoveryCodes.value = (data as { recoveryCodes: string[] }).recoveryCodes
      setup.value = null
      await fetchStatus()
    }
  }

  // purpose=enable：綁定 Email 驗證碼；verify：關閉或重新產生復原碼時以 Email 驗證碼當第二因子。
  async function sendEmailCode(currentPassword: string, purpose: 'enable' | 'verify') {
    const { ok } = await post('/email-otp/send', { currentPassword, purpose })

    return ok
  }

  async function enableEmailOtp(code: string) {
    const { ok, data } = await post('/email-otp/enable', { code })

    if (ok) {
      recoveryCodes.value = (data as { recoveryCodes: string[] }).recoveryCodes
      await fetchStatus()
    }

    return ok
  }

  type SecondFactorInput = { code?: string; emailCode?: string; recoveryCode?: string }

  async function disableEmailOtp(currentPassword: string, secondFactor: SecondFactorInput) {
    const { ok } = await post('/email-otp/disable', { currentPassword, ...secondFactor })

    if (ok) {
      await fetchStatus()
      if (!status.value?.enabled) {
        recoveryCodes.value = []
      }
    }

    return ok
  }

  async function regenerate(currentPassword: string, secondFactor: SecondFactorInput) {
    const { ok, data } = await post('/recovery-codes', { currentPassword, ...secondFactor })

    if (ok) {
      recoveryCodes.value = (data as { recoveryCodes: string[] }).recoveryCodes
      await fetchStatus()
    }

    return ok
  }

  async function disable(currentPassword: string, secondFactor: SecondFactorInput) {
    const { ok } = await post('/disable', { currentPassword, ...secondFactor })

    if (ok) {
      await fetchStatus()
      if (!status.value?.enabled) {
        recoveryCodes.value = []
      }
    }

    return ok
  }

  return {
    isLoading,
    error,
    status,
    setup,
    recoveryCodes,
    fetchStatus,
    startSetup,
    enable,
    sendEmailCode,
    enableEmailOtp,
    disableEmailOtp,
    regenerate,
    disable,
  }
}
