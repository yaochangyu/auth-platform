import { ref, shallowRef } from 'vue'
import type { ProblemDetails, VerifyEmailResponse } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''
const FALLBACK_ERROR: ProblemDetails = { type: 'about:blank', title: '發生未預期的錯誤，請稍後再試。', status: 500 }

export function useVerification() {
  const isVerifying = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const result = ref<VerifyEmailResponse | null>(null)

  async function verifyEmail(verificationToken: string) {
    isVerifying.value = true
    error.value = null
    result.value = null

    try {
      const response = await apiFetch(`${API_BASE}/api/v1/auth/verify-email`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ verificationToken }),
      })
      const data = await response.json()

      if (response.ok) {
        result.value = data as VerifyEmailResponse
      } else {
        error.value = data as ProblemDetails
      }
    } finally {
      isVerifying.value = false
    }
  }

  return { isVerifying, error, result, verifyEmail }
}

/** 寄送 LDAP 員工 Email 驗證信的狀態與請求。 */
export function useEmployeeEmailVerification() {
  const isSending = shallowRef(false)
  const sent = shallowRef(false)
  const error = shallowRef<ProblemDetails | null>(null)

  async function sendVerification(): Promise<void> {
    isSending.value = true
    error.value = null
    try {
      const response = await apiFetch(`${API_BASE}/api/v1/member/email/verification`, {
        method: 'POST',
        credentials: 'include',
      })
      if (response.ok) {
        sent.value = true
      } else {
        const problem = (await response.json().catch(() => null)) as ProblemDetails | null
        error.value = problem?.title ? problem : FALLBACK_ERROR
      }
    } catch {
      error.value = FALLBACK_ERROR
    } finally {
      isSending.value = false
    }
  }

  return { isSending, sent, error, sendVerification }
}
