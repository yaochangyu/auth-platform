import { ref } from 'vue'
import type { ProblemDetails, TotpSetup, TwoFactorStatus } from '@/types/auth'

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
      const response = await fetch(`${BASE}${path}`, {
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
    const response = await fetch(BASE, { credentials: 'include' })

    if (response.ok) {
      status.value = (await response.json()) as TwoFactorStatus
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

  async function regenerate(currentPassword: string, code: string) {
    const { ok, data } = await post('/recovery-codes', { currentPassword, code })

    if (ok) {
      recoveryCodes.value = (data as { recoveryCodes: string[] }).recoveryCodes
      await fetchStatus()
    }
  }

  async function disable(currentPassword: string, code: string) {
    const { ok } = await post('/disable', { currentPassword, code })

    if (ok) {
      recoveryCodes.value = []
      await fetchStatus()
    }
  }

  return { isLoading, error, status, setup, recoveryCodes, fetchStatus, startSetup, enable, regenerate, disable }
}
