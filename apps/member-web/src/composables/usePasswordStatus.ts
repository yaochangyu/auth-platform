import type { PasswordStatus } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'
import { isConnectionError } from '@/lib/connectionError'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

// 未登入或伺服器回錯回 null，由呼叫端當作「不需處理」；連線失敗回 'connection-error'。
export async function fetchPasswordStatus(): Promise<PasswordStatus | 'connection-error' | null> {
  try {
    const response = await apiFetch(`${API_BASE}/api/v1/member/password/status`, { credentials: 'include' })
    if (isConnectionError(response)) {
      return 'connection-error'
    }
    return response.ok ? ((await response.json()) as PasswordStatus) : null
  } catch {
    return null
  }
}
