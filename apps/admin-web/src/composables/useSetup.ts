import { ref } from 'vue'
import { problemOf } from '@/composables/useApi'
import { isConnectionError, safeFetch } from '@/lib/connectionError'
import type { ProblemDetails } from '@/types/problem'

export interface FirstAdminForm {
  token: string
  email: string
  password: string
  confirmPassword: string
  displayName: string
}

export type SetupCheckResult = 'required' | 'not-required' | 'connection-error'

// 初始設定不需要登入，不走 apiRequest（它會帶 Token 並在 401 時重新登入）。
// 伺服器回錯視為不需要：照常走登入流程；連線失敗則回報連線錯誤。
export async function isSetupRequired(): Promise<SetupCheckResult> {
  const response = await safeFetch('/api/v1/setup')
  if (isConnectionError(response)) {
    return 'connection-error'
  }
  if (!response.ok) {
    return 'not-required'
  }
  const data = (await response.json().catch(() => null)) as { required?: boolean } | null
  return data?.required ? 'required' : 'not-required'
}

export function useSetup() {
  const isSubmitting = ref(false)
  const error = ref<ProblemDetails | null>(null)

  async function createFirstAdmin(form: FirstAdminForm): Promise<boolean> {
    isSubmitting.value = true
    error.value = null
    try {
      const response = await safeFetch('/api/v1/setup/admin', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(form),
      })
      if (!response.ok) {
        error.value = await problemOf(response)
      }

      return response.ok
    } finally {
      isSubmitting.value = false
    }
  }

  return { isSubmitting, error, createFirstAdmin }
}
