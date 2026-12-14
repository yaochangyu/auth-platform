import { ref } from 'vue'
import type { ConfirmEmailChangeResponse, ProblemDetails } from '@/types/auth'
import { useAuthStore } from '@/stores/auth'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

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
      return await fetch(`${API_BASE}${url}`, {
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
      await store.fetchProfile()
      message.value = '顯示名稱已更新。'
    } else {
      error.value = (await response.json()) as ProblemDetails
    }
  }

  // secondFactor 只有已啟用 2FA 的會員才需要；留空時不送，由後端回 two-factor-required。
  async function requestEmailChange(newEmail: string, currentPassword: string, secondFactor = '') {
    const response = await send('/api/v1/member/email-change', 'POST', { newEmail, currentPassword, ...(secondFactor ? { code: secondFactor.trim() } : {}) })
    const data = await response.json()

    if (response.ok) {
      message.value = (data as { message: string }).message
    } else {
      error.value = data as ProblemDetails
    }
  }

  return { isSubmitting, error, message, updateDisplayName, requestEmailChange }
}

export function useConfirmEmailChange() {
  const isConfirming = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const result = ref<ConfirmEmailChangeResponse | null>(null)

  async function confirm(verificationToken: string) {
    isConfirming.value = true
    error.value = null

    try {
      const response = await fetch(`${API_BASE}/api/v1/auth/confirm-email-change`, {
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
