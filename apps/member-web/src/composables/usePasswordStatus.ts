import type { PasswordStatus } from '@/types/auth'
import { apiFetch } from '@/lib/apiFetch'

const API_BASE = import.meta.env.VITE_API_BASE_URL ?? ''

// 未登入或查詢失敗回 null，由呼叫端當作「不需處理」；真正的限制由後端執行。
export async function fetchPasswordStatus(): Promise<PasswordStatus | null> {
  try {
    const response = await apiFetch(`${API_BASE}/api/v1/member/password/status`, { credentials: 'include' })
    return response.ok ? ((await response.json()) as PasswordStatus) : null
  } catch {
    return null
  }
}
