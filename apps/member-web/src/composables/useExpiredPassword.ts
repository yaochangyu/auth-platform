import { ref } from 'vue'
import type { LoginResponse, ProblemDetails } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

// 登入時發現密碼到期：以短效票證設定新密碼，成功即登入。
export function useExpiredPassword() {
  const isSubmitting = ref(false)
  const error = ref<ProblemDetails | null>(null)

  async function changeExpiredPassword(payload: {
    changeToken: string
    currentPassword?: string
    newPassword: string
    confirmPassword: string
  }) {
    isSubmitting.value = true
    error.value = null

    try {
      const response = await apiFetch(`${API_BASE}/api/v1/auth/expired-password`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'include',
        body: JSON.stringify(payload),
      })
      const data = await response.json()

      if (response.ok) {
        return data as LoginResponse
      }

      error.value = data as ProblemDetails
      return null
    } finally {
      isSubmitting.value = false
    }
  }

  return { isSubmitting, error, changeExpiredPassword }
}
