import { ref } from 'vue'
import { apiRequest, problemOf } from '@/composables/useApi'
import type { Administrator, MemberReinstatementResponse, MemberSuspensionResponse } from '@/types/admin'
import type { ProblemDetails } from '@/types/problem'

// 這組端點由 identity-api 提供（同源代理）。
const BASE = '/api/v1/admin/members'

export function useAdminMembers() {
  const isLoading = ref(false)
  const isSaving = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const members = ref<Administrator[] | null>(null)

  async function run(path: string, init?: RequestInit): Promise<Response | null> {
    error.value = null
    const response = await apiRequest(path, init)
    if (response.ok) {
      return response
    }

    error.value = await problemOf(response)
    return null
  }

  async function search(email: string) {
    members.value = null
    isLoading.value = true
    try {
      const response = await run(`${BASE}?${new URLSearchParams({ email })}`)
      if (response) {
        members.value = ((await response.json()) as { items: Administrator[] }).items
      }
    } finally {
      isLoading.value = false
    }
  }

  async function postAction<T>(path: string, body: Record<string, unknown>): Promise<T | null> {
    isSaving.value = true
    try {
      const response = await run(path, { method: 'POST', body: JSON.stringify(body) })
      return response ? ((await response.json()) as T) : null
    } finally {
      isSaving.value = false
    }
  }

  const suspend = (memberId: string, currentPassword: string, reason: string) =>
    postAction<MemberSuspensionResponse>(`${BASE}/suspensions`, { memberId, currentPassword, reason })

  const reinstate = (memberId: string, currentPassword: string, reason?: string) =>
    postAction<MemberReinstatementResponse>(`${BASE}/reinstatements`, {
      memberId,
      currentPassword,
      ...(reason?.trim() ? { reason: reason.trim() } : {}),
    })

  return { isLoading, isSaving, error, members, search, suspend, reinstate }
}
