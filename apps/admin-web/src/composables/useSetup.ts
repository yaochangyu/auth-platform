import { ref } from 'vue'
import { problemOf } from '@/composables/useApi'
import type { ProblemDetails } from '@/types/problem'

export interface FirstAdminForm {
  token: string
  email: string
  password: string
  confirmPassword: string
  displayName: string
}

// 初始設定不需要登入，不走 apiRequest（它會帶 Token 並在 401 時重新登入）。
// 查詢失敗視為不需要：照常走登入流程。
export async function isSetupRequired(): Promise<boolean> {
  try {
    const response = await fetch('/api/v1/setup')
    return response.ok && ((await response.json()) as { required: boolean }).required
  } catch {
    return false
  }
}

export function useSetup() {
  const isSubmitting = ref(false)
  const error = ref<ProblemDetails | null>(null)

  async function createFirstAdmin(form: FirstAdminForm): Promise<boolean> {
    isSubmitting.value = true
    error.value = null
    try {
      const response = await fetch('/api/v1/setup/admin', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(form),
      })
      if (!response.ok) {
        error.value = await problemOf(response)
      }

      return response.ok
    } catch {
      error.value = { title: '無法連線到伺服器，請稍後再試。', status: 0 }
      return false
    } finally {
      isSubmitting.value = false
    }
  }

  return { isSubmitting, error, createFirstAdmin }
}
