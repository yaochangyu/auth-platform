import { ref } from 'vue'
import type { ConfirmEmailChangeResponse, ProblemDetails } from '@/types/auth'
import { clearConnectionError, getNavigationSeq, showConnectionError } from '@/composables/useConnectionBanner'
import { useAuthStore } from '@/stores/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

export type SecondFactorKind = 'totp' | 'email' | 'recovery'

export function useAccountEdit() {
  const store = useAuthStore()
  const isSubmitting = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const message = ref<string | null>(null)

  async function send(url: string, method: string, body: unknown) {
    isSubmitting.value = true
    error.value = null
    message.value = null

    try {
      return await apiFetch(`${API_BASE}${url}`, {
        method,
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      })
    } finally {
      isSubmitting.value = false
    }
  }

  async function updateDisplayName(displayName: string) {
    const response = await send('/api/v1/member/profile', 'PATCH', { displayName })

    if (response.ok) {
      const seq = getNavigationSeq()
      const profileStatus = await store.fetchProfile()
      if (seq === getNavigationSeq()) {
        if (profileStatus === 'connection-error') {
          showConnectionError(async () => {
            if ((await store.fetchProfile()) !== 'connection-error') {
              clearConnectionError(seq)
            }
          }, seq)
        } else {
          clearConnectionError(seq)
        }
      }
      message.value = '顯示名稱已更新。'
    } else {
      error.value = (await response.json()) as ProblemDetails
    }
  }

  // 第二因子只有已啟用 2FA 的會員才需要；留空時不送，由後端回 two-factor-required。
  // kind 對應 API 的欄位：totp→code、email→emailCode、recovery→recoveryCode。
  async function requestEmailChange(newEmail: string, currentPassword: string, secondFactor = '', kind: SecondFactorKind = 'totp') {
    const field = { totp: 'code', email: 'emailCode', recovery: 'recoveryCode' }[kind]
    const response = await send('/api/v1/member/email-change', 'POST', { newEmail, currentPassword, ...(secondFactor ? { [field]: secondFactor.trim() } : {}) })
    const data = await response.json()

    if (response.ok) {
      message.value = (data as { message: string }).message
    } else {
      error.value = data as ProblemDetails
    }
  }

  // 寄 Email 驗證碼到目前信箱，供變更 Email 時當第二因子（purpose=verify，須帶目前密碼）。
  async function sendEmailOtp(currentPassword: string) {
    const response = await send('/api/v1/member/two-factor/email-otp/send', 'POST', { currentPassword, purpose: 'verify' })

    if (response.ok) {
      message.value = '驗證碼已寄到目前的 Email，請於 10 分鐘內輸入。'
    } else {
      error.value = (await response.json()) as ProblemDetails
    }
  }

  async function sendSmsOtp(phoneNumber: string) {
    const response = await send('/api/v1/auth/send-sms-otp', 'POST', { phoneNumber, purpose: 'PhoneVerification' })
    const data = await response.json()

    if (response.ok) {
      message.value = (data as { message: string }).message
    } else {
      error.value = data as ProblemDetails
    }
  }

  async function changePhone(phoneNumber: string, code: string, currentPassword: string) {
    const response = await send('/api/v1/member/phone', 'PUT', { phoneNumber, code: code.trim(), currentPassword })
    const data = await response.json()

    if (response.ok) {
      message.value = (data as { message: string }).message
    } else {
      error.value = data as ProblemDetails
    }

    return response.ok
  }

  return { isSubmitting, error, message, updateDisplayName, requestEmailChange, sendEmailOtp, sendSmsOtp, changePhone }
}

export function useConfirmEmailChange() {
  const isConfirming = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const result = ref<ConfirmEmailChangeResponse | null>(null)

  async function confirm(verificationToken: string) {
    isConfirming.value = true
    error.value = null

    try {
      const response = await apiFetch(`${API_BASE}/api/v1/auth/confirm-email-change`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ verificationToken }),
      })
      const data = await response.json()

      if (response.ok) {
        result.value = data as ConfirmEmailChangeResponse
      } else {
        error.value = data as ProblemDetails
      }
    } finally {
      isConfirming.value = false
    }
  }

  return { isConfirming, error, result, confirm }
}
