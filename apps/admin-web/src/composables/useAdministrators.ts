import { ref } from 'vue'
import { apiRequest, problemOf } from '@/composables/useApi'
import type { Administrator } from '@/types/admin'
import type { ProblemDetails } from '@/types/problem'

// 這組端點由 identity-api 提供（同源代理）。
const BASE = '/api/v1/admin/administrators'

export function useAdministrators() {
  const isLoading = ref(false)
  const isSaving = ref(false)
  const error = ref<ProblemDetails | null>(null)
  const administrators = ref<Administrator[]>([])
  const candidates = ref<Administrator[] | null>(null)

  async function run(path: string, init?: RequestInit): Promise<Response | null> {
    error.value = null
    const response = await apiRequest(path, init)
    if (response.ok) {
      return response
    }

    error.value = await problemOf(response)
    return null
  }

  async function fetchList() {
    isLoading.value = true
    try {
      const response = await run(BASE)
      if (response) {
        administrators.value = ((await response.json()) as { items: Administrator[] }).items
      }
    } finally {
      isLoading.value = false
    }
  }

  async function search(email: string) {
    candidates.value = null
    const response = await run(`${BASE}/candidates?${new URLSearchParams({ email })}`)
    if (response) {
      candidates.value = ((await response.json()) as { items: Administrator[] }).items
    }
  }

  async function change(path: string, memberId: string, currentPassword: string): Promise<boolean> {
    isSaving.value = true
    try {
      return (await run(path, { method: 'POST', body: JSON.stringify({ memberId, currentPassword }) })) !== null
    } finally {
      isSaving.value = false
    }
  }

  const grant = (memberId: string, password: string) => change(BASE, memberId, password)
  const revoke = (memberId: string, password: string) => change(`${BASE}/revocations`, memberId, password)
  const promote = (memberId: string, password: string) => change(`${BASE}/super-admins`, memberId, password)
  const demote = (memberId: string, password: string) => change(`${BASE}/super-admins/revocations`, memberId, password)

  return { isLoading, isSaving, error, administrators, candidates, fetchList, search, grant, revoke, promote, demote }
}
